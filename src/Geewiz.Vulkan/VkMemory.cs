using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkImage = Silk.NET.Vulkan.Image;

namespace Geewiz.Vulkan;

/// <summary>
/// The card's memory, taken from the driver in large blocks and handed out in pieces: one allocation per buffer or image would run into the driver's limit on
/// allocations (a few thousand on many) and make every new mesh or picture a slow call. Blocks are kept per kind of memory, buffers apart from images (so a
/// buffer never shares a page with an image, whatever the card's granularity). A piece is found first-fit in the block's free ranges, and freed ranges are
/// merged with their neighbours. Anything larger than half a block gets an allocation of its own. Memory the processor can see is mapped once, for good.
/// </summary>
public sealed unsafe partial class VkGpu
{
    const ulong BlockSize = 64ul << 20, SmallBlockSize = 16ul << 20;

    sealed class Block
    {
        public DeviceMemory Memory;
        public ulong Size;
        public nint Mapped;
        public uint Type;
        public bool Linear;
        public int Live;
        // Free ranges, by offset.
        public readonly List<(ulong Offset, ulong Size)> Free = [];
    }

    readonly record struct Piece(Block? Block, DeviceMemory Memory, ulong Offset, ulong Size, nint Mapped);

    readonly List<Block> _blocks = [];
    readonly Dictionary<ulong, Piece> _bufferPieces = [], _imagePieces = [];
    int _dedicated;

    /// <summary>What the allocator holds: driver allocations made, blocks, bytes in blocks, bytes handed out (for the profiler).</summary>
    public (int Allocations, int Blocks, ulong BlockBytes, ulong UsedBytes) MemoryStats
    {
        get
        {
            ulong blockBytes = 0, free = 0;
            foreach (var b in _blocks)
            {
                blockBytes += b.Size;
                foreach (var f in b.Free) free += f.Size;
            }
            var dedicated = _bufferPieces.Values.Concat(_imagePieces.Values).Where(p => p.Block is null).Aggregate(0ul, (s, p) => s + p.Size);
            return (_blocks.Count + _dedicated, _blocks.Count, blockBytes, blockBytes - free + dedicated);
        }
    }

    bool HostVisible(uint type) => (_memory.MemoryTypes[(int)type].PropertyFlags & MemoryPropertyFlags.HostVisibleBit) != 0;

    /// <summary>A piece of memory of <paramref name="type"/> that meets <paramref name="needs"/>, or null when the card is out of it.</summary>
    Piece? Allocate(MemoryRequirements needs, uint type, bool linear)
    {
        var deviceLocalHost = (_memory.MemoryTypes[(int)type].PropertyFlags & (MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit))
            == (MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit);
        // (The window of card memory the processor sees is small without resizable BAR: smaller blocks there.)
        var blockSize = deviceLocalHost ? SmallBlockSize : BlockSize;
        if (needs.Size > blockSize / 2)
        {
            var memory = AllocateMemory(needs.Size, type);
            if (memory is not { } dedicated) return null;
            _dedicated++;
            return new Piece(null, dedicated, 0, needs.Size, HostVisible(type) ? MapWhole(dedicated) : 0);
        }
        var alignment = Math.Max(needs.Alignment, 1);
        foreach (var block in _blocks)
            if (block.Type == type && block.Linear == linear && Take(block, needs.Size, alignment) is { } piece) return piece;
        var made = AllocateMemory(blockSize, type);
        if (made is not { } blockMemory) return null;
        var fresh = new Block { Memory = blockMemory, Size = blockSize, Type = type, Linear = linear, Mapped = HostVisible(type) ? MapWhole(blockMemory) : 0 };
        fresh.Free.Add((0, blockSize));
        _blocks.Add(fresh);
        return Take(fresh, needs.Size, alignment);
    }

    nint MapWhole(DeviceMemory memory)
    {
        void* mapped;
        Check(Vk.MapMemory(Device, memory, 0, Vk.WholeSize, 0, &mapped), "mapping memory");
        return (nint)mapped;
    }

    DeviceMemory? AllocateMemory(ulong size, uint type)
    {
        // Rays read meshes by their address on the card, which memory has to be asked to give.
        var addressed = new MemoryAllocateFlagsInfo { SType = StructureType.MemoryAllocateFlagsInfo, Flags = MemoryAllocateFlags.DeviceAddressBit };
        var alloc = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = size, MemoryTypeIndex = type, PNext = TracesRays ? &addressed : null };
        DeviceMemory memory;
        var result = Vk.AllocateMemory(Device, &alloc, null, &memory);
        if (result is Result.ErrorOutOfDeviceMemory or Result.ErrorOutOfHostMemory) return null;
        Check(result, "allocating memory");
        return memory;
    }

    static Piece? Take(Block block, ulong size, ulong alignment)
    {
        for (var i = 0; i < block.Free.Count; i++)
        {
            var (offset, length) = block.Free[i];
            var start = (offset + alignment - 1) / alignment * alignment;
            var end = start + size;
            if (end > offset + length) continue;
            // What is left either side stays free.
            block.Free.RemoveAt(i);
            if (end < offset + length) block.Free.Insert(i, (end, offset + length - end));
            if (start > offset) block.Free.Insert(i, (offset, start - offset));
            block.Live++;
            return new Piece(block, block.Memory, start, size, block.Mapped == 0 ? 0 : block.Mapped + (nint)start);
        }
        return null;
    }

    void Release(Piece piece)
    {
        if (piece.Block is not { } block)
        {
            if (piece.Mapped != 0) Vk.UnmapMemory(Device, piece.Memory);
            Vk.FreeMemory(Device, piece.Memory, null);
            _dedicated--;
            return;
        }
        var free = block.Free;
        var at = 0;
        while (at < free.Count && free[at].Offset < piece.Offset) at++;
        free.Insert(at, (piece.Offset, piece.Size));
        // Merged with the ranges either side when they touch.
        if (at + 1 < free.Count && free[at].Offset + free[at].Size == free[at + 1].Offset)
        {
            free[at] = (free[at].Offset, free[at].Size + free[at + 1].Size);
            free.RemoveAt(at + 1);
        }
        if (at > 0 && free[at - 1].Offset + free[at - 1].Size == free[at].Offset)
        {
            free[at - 1] = (free[at - 1].Offset, free[at - 1].Size + free[at].Size);
            free.RemoveAt(at);
        }
        block.Live--;
        // An empty block goes back to the driver, unless it is the last of its kind (kept, so making and freeing one thing doesn't churn).
        if (block.Live == 0 && _blocks.Count(b => b.Type == block.Type && b.Linear == block.Linear) > 1)
        {
            if (block.Mapped != 0) Vk.UnmapMemory(Device, block.Memory);
            Vk.FreeMemory(Device, block.Memory, null);
            _blocks.Remove(block);
        }
    }

    /// <summary>Binds memory to a buffer (its piece remembered by the buffer), or false when the card is out of that kind of memory.</summary>
    internal bool BindBuffer(VkBuffer buffer, uint type, out DeviceMemory memory)
    {
        Vk.GetBufferMemoryRequirements(Device, buffer, out var needs);
        memory = default;
        if (Allocate(needs, type, linear: true) is not { } piece) return false;
        Check(Vk.BindBufferMemory(Device, buffer, piece.Memory, piece.Offset), "binding a buffer's memory");
        _bufferPieces[buffer.Handle] = piece;
        memory = piece.Memory;
        return true;
    }

    /// <summary>Binds memory of the kind <paramref name="wanted"/> to an image (its piece remembered by the image).</summary>
    internal DeviceMemory BindImage(VkImage image, MemoryPropertyFlags wanted)
    {
        Vk.GetImageMemoryRequirements(Device, image, out var needs);
        var piece = Allocate(needs, MemoryType(needs.MemoryTypeBits, wanted), linear: false) ?? throw new InvalidOperationException("Vulkan: out of memory on the card for an image.");
        Check(Vk.BindImageMemory(Device, image, piece.Memory, piece.Offset), "binding an image's memory");
        _imagePieces[image.Handle] = piece;
        return piece.Memory;
    }

    /// <summary>Where a buffer the processor can see is, in the processor's address space (mapped for good: never unmapped by callers).</summary>
    internal nint Map(VkBuffer buffer) =>
        _bufferPieces.TryGetValue(buffer.Handle, out var piece) && piece.Mapped != 0 ? piece.Mapped : throw new InvalidOperationException("Vulkan: that buffer isn't in memory the processor sees.");

    /// <summary>Destroys a buffer and gives its memory back.</summary>
    internal void Free(VkBuffer buffer, DeviceMemory memory = default)
    {
        if (buffer.Handle == 0) return;
        Vk.DestroyBuffer(Device, buffer, null);
        if (_bufferPieces.Remove(buffer.Handle, out var piece)) Release(piece);
    }

    /// <summary>Destroys an image and gives its memory back.</summary>
    internal void FreeImage(VkImage image)
    {
        if (image.Handle == 0) return;
        Vk.DestroyImage(Device, image, null);
        if (_imagePieces.Remove(image.Handle, out var piece)) Release(piece);
    }

    void FreeAllMemory()
    {
        foreach (var piece in _bufferPieces.Values.Concat(_imagePieces.Values).Where(p => p.Block is null)) Vk.FreeMemory(Device, piece.Memory, null);
        foreach (var block in _blocks) Vk.FreeMemory(Device, block.Memory, null);
        _blocks.Clear();
        _bufferPieces.Clear();
        _imagePieces.Clear();
    }
}
