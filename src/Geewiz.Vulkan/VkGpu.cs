using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkImage = Silk.NET.Vulkan.Image;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Geewiz.Vulkan;

/// <summary>
/// Owns the Vulkan instance, selected device, graphics queue and optional presentation surface.
/// </summary>
public sealed unsafe partial class VkGpu : IDisposable
{
    internal readonly Vk Vk = Vk.GetApi();
    internal Instance Instance;
    internal PhysicalDevice Physical;
    internal Device Device;
    internal Queue Queue;
    internal uint Family;
    internal bool SupportsCompute;
    internal CommandPool Pool;
    /// <summary>The window's surface (a null handle offscreen), and the surface and swapchain entry points.</summary>
    internal SurfaceKHR Surface;
    internal KhrSurface? _surfaceExtension;
    internal KhrSwapchain? Swapchains;
    PhysicalDeviceMemoryProperties _memory;

    /// <summary>The graphics card (or software device) it draws with.</summary>
    public string DeviceName { get; private set; } = "";

    /// <summary>Vulkan physical device UUID for explicit device selection.</summary>
    public byte[] DeviceUuid { get; private set; } = [];

    /// <summary>What a storage buffer's offset must be a multiple of on this device.</summary>
    public ulong StorageAlignment { get; private set; } = 256;


    /// <summary>Whether the device was made able to trace rays (see <see cref="VkPathTracer"/>).</summary>
    public bool TracesRays { get; private set; }

    /// <summary>Set before a device is made to have it trace rays, where the card can. Off by default: only the reference path tracer wants it.</summary>
    [ThreadStatic] public static bool WantRays;

    VkGpu() { }

    /// <summary>
    /// Selects by UUID, then by preferred name or GEEWIZ_VULKAN_DEVICE, then by device type.
    /// Returns null and a reason when no suitable device is available.
    /// </summary>
    public static VkGpu? TryCreate(out string? why, string? preferred = null, byte[]? uuid = null) => TryCreate(out why, null, preferred, uuid);

    /// <summary>
    /// A device that can also present to a window: <paramref name="window"/> gives the instance extensions its surface needs and makes the surface once the
    /// instance exists (the device chosen must be able to present to it). Null window: offscreen only.
    /// </summary>
    public static VkGpu? TryCreate(out string? why, VkWindowSurface? window, string? preferred = null, byte[]? uuid = null)
    {
        var gpu = new VkGpu();
        try
        {
            gpu.Create(preferred ?? Environment.GetEnvironmentVariable("GEEWIZ_VULKAN_DEVICE"), uuid, window);
            why = null;
            return gpu;
        }
        catch (Exception e) when (e is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            gpu.Dispose();
            why = e.Message;
            return null;
        }
    }

    /// <summary>Waits until the card has finished everything given to it.</summary>
    public void WaitIdle()
    {
        if (Device.Handle == 0) return;
        Vk.DeviceWaitIdle(Device);
        _completed = _submitted;
        _fenced.Clear();
        Collect();
    }

    // ---------------------------------------------------------------- retirement
    // Every submission to the queue is numbered. Something let go of is destroyed once the submission after it (which may still use it: it can be recorded
    // into commands not yet submitted) has finished. A fence's signal covers all work submitted before it, so any finished fence finishes every earlier
    // submission too, those without a fence of their own included.

    ulong _submitted, _completed;
    readonly List<(ulong Serial, Fence Fence)> _fenced = [];
    readonly Queue<(ulong After, Action Destroy)> _retired = new();

    /// <summary>How many submissions have been made, and how many are known to have finished.</summary>
    public (ulong Submitted, ulong Completed) Serials => (_submitted, _completed);

    /// <summary>Things retired and not yet destroyed (waiting for the card).</summary>
    public int Retiring => _retired.Count;

    /// <summary>Submits to the queue, numbering the submission (every submission goes through here).</summary>
    internal Result Submit(SubmitInfo* submit, Fence fence)
    {
        var result = Vk.QueueSubmit(Queue, 1, submit, fence);
        if (result != Result.Success) return result;
        _submitted++;
        if (fence.Handle != 0)
        {
            // A fence is reused: its earlier submission is covered by this one.
            _fenced.RemoveAll(f => f.Fence.Handle == fence.Handle);
            _fenced.Add((_submitted, fence));
        }
        return result;
    }

    /// <summary>Waits for everything submitted so far (a synchronous read back or upload).</summary>
    internal void WaitQueue()
    {
        Vk.QueueWaitIdle(Queue);
        _completed = _submitted;
        _fenced.Clear();
        Collect();
    }

    /// <summary>
    /// Destroys <paramref name="destroy"/>'s things once the card can no longer be using them: after the next submission has finished, plus
    /// <paramref name="moreSubmissions"/> more (for what the presentation engine holds, which no fence covers).
    /// </summary>
    public void Retire(Action destroy, int moreSubmissions = 0)
    {
        if (Device.Handle == 0) return;
        _retired.Enqueue((_submitted + 1 + (ulong)moreSubmissions, destroy));
    }

    /// <summary>Shutting down: waits for the card, then destroys everything retired (nothing is left to submit that could use it).</summary>
    public void DestroyRetired()
    {
        if (Device.Handle == 0) return;
        WaitIdle();
        while (_retired.Count > 0) _retired.Dequeue().Destroy();
    }

    /// <summary>Destroys what was retired and is now finished with. Cheap: called at the start of each frame.</summary>
    public void Collect()
    {
        if (Device.Handle == 0) return;
        for (var i = _fenced.Count - 1; i >= 0; i--)
        {
            if (Vk.GetFenceStatus(Device, _fenced[i].Fence) != Result.Success) continue;
            // (A fence reset for a later submission reads unsignalled: then only what is known finished counts.)
            if (_fenced[i].Serial > _completed) _completed = _fenced[i].Serial;
            _fenced.RemoveRange(0, i + 1);
            break;
        }
        // Retired in order, so their serials only grow: (a later moreSubmissions may be smaller, but that only delays the ones behind it).
        while (_retired.Count > 0 && _retired.Peek().After <= _completed) _retired.Dequeue().Destroy();
    }

    internal static void Check(Result result, string what)
    {
        if (result != Result.Success) throw new InvalidOperationException($"Vulkan: {what} failed ({result}).");
    }

    void Create(string? preferred, byte[]? uuid, VkWindowSurface? window)
    {
        var name = (byte*)SilkMarshal.StringToPtr("Geewiz");
        var layer = (byte*)SilkMarshal.StringToPtr("VK_LAYER_KHRONOS_validation");
        // Debug labels (VK_EXT_debug_utils) where the loader offers them: they name each pass for GPU tools such as Nsight Graphics and RenderDoc.
        var labels = InstanceExtensionAvailable("VK_EXT_debug_utils");
        var instanceExtensions = (window?.InstanceExtensions ?? []).Concat(labels ? ["VK_EXT_debug_utils"] : []).Distinct().ToArray();
        // MoltenVK devices are hidden by the Vulkan loader until portability enumeration is requested.
        var portable = OperatingSystem.IsMacOS() && InstanceExtensionAvailable("VK_KHR_portability_enumeration");
        if (portable) instanceExtensions = [.. instanceExtensions, "VK_KHR_portability_enumeration"];
        var labelExtension = (byte*)SilkMarshal.StringArrayToPtr(instanceExtensions);
        try
        {
            var app = new ApplicationInfo { SType = StructureType.ApplicationInfo, PApplicationName = name, PEngineName = name, ApiVersion = Vk.Version12 };
            var info = new InstanceCreateInfo { SType = StructureType.InstanceCreateInfo, PApplicationInfo = &app };
            if (portable) info.Flags |= InstanceCreateFlags.EnumeratePortabilityBitKhr;
            // The Khronos validation layer, when asked for (and installed): it reports misuse of the API, at a cost.
            var validate = Environment.GetEnvironmentVariable("GEEWIZ_VULKAN_VALIDATION") == "1";
            if (validate && !LayerAvailable("VK_LAYER_KHRONOS_validation"))
                Geewiz.Core.Log.Warning("Vulkan validation requested but VK_LAYER_KHRONOS_validation is unavailable.");
            else if (validate)
            {
                info.EnabledLayerCount = 1;
                info.PpEnabledLayerNames = &layer;
            }
            if (instanceExtensions.Length > 0)
            {
                info.EnabledExtensionCount = (uint)instanceExtensions.Length;
                info.PpEnabledExtensionNames = (byte**)labelExtension;
            }
            Instance instance;
            Check(Vk.CreateInstance(&info, null, &instance), "creating an instance");
            Instance = instance;
            if (labels)
            {
                _beginLabel = (delegate* unmanaged<CommandBuffer, DebugUtilsLabelEXT*, void>)Vk.GetInstanceProcAddr(Instance, "vkCmdBeginDebugUtilsLabelEXT").Handle;
                _endLabel = (delegate* unmanaged<CommandBuffer, void>)Vk.GetInstanceProcAddr(Instance, "vkCmdEndDebugUtilsLabelEXT").Handle;
            }
        }
        finally
        {
            SilkMarshal.Free((nint)labelExtension);
            SilkMarshal.Free((nint)name);
            SilkMarshal.Free((nint)layer);
        }

        // The window's surface, once the instance exists (the device chosen must present to it).
        if (window is not null)
        {
            Surface = new SurfaceKHR(window.Create(Instance.Handle));
            if (!Vk.TryGetInstanceExtension(Instance, out _surfaceExtension)) throw new InvalidOperationException("Vulkan: no VK_KHR_surface.");
        }

        uint count = 0;
        Vk.EnumeratePhysicalDevices(Instance, &count, null);
        if (count == 0) throw new InvalidOperationException("Vulkan: there is no device.");
        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* d = devices) Vk.EnumeratePhysicalDevices(Instance, &count, d);
        var candidates = devices.Select(d =>
        {
            var id = new PhysicalDeviceIDProperties { SType = StructureType.PhysicalDeviceIDProperties };
            var props = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &id };
            Vk.GetPhysicalDeviceProperties2(d, &props);
            return (Device: d, Name: SilkMarshal.PtrToString((nint)props.Properties.DeviceName) ?? "?", props.Properties.DeviceType, Uuid: new ReadOnlySpan<byte>(id.DeviceUuid, 16).ToArray(),
                Storage: props.Properties.Limits.MinStorageBufferOffsetAlignment);
        }).ToList();
        // A graphics-only family cannot drive a window. Try the next GPU when
        // the preferred device has no queue capable of both operations.
        foreach (var candidate in candidates
            .OrderByDescending(c => uuid is { Length: 16 } && c.Uuid.AsSpan().SequenceEqual(uuid))
            .ThenByDescending(c => preferred is { Length: > 0 } && c.Name.Contains(preferred, StringComparison.OrdinalIgnoreCase))
            .ThenBy(c => c.DeviceType == PhysicalDeviceType.DiscreteGpu ? 0 : c.DeviceType == PhysicalDeviceType.IntegratedGpu ? 1 : 2))
        {
            uint families = 0;
            Vk.GetPhysicalDeviceQueueFamilyProperties(candidate.Device, &families, null);
            var queueProps = new QueueFamilyProperties[families];
            fixed (QueueFamilyProperties* p = queueProps) Vk.GetPhysicalDeviceQueueFamilyProperties(candidate.Device, &families, p);
            for (uint i = 0; i < families; ++i)
            {
                if ((queueProps[i].QueueFlags & QueueFlags.GraphicsBit) == 0) continue;
                if (_surfaceExtension != null)
                {
                    Silk.NET.Core.Bool32 presents;
                    if (_surfaceExtension.GetPhysicalDeviceSurfaceSupport(candidate.Device, i, Surface, &presents) != Result.Success || !presents) continue;
                }
                SupportsCompute = (queueProps[i].QueueFlags & QueueFlags.ComputeBit) != 0;
                (Physical, DeviceName, DeviceUuid, Family, StorageAlignment) = (candidate.Device, candidate.Name, candidate.Uuid, i, Math.Max(candidate.Storage, 1ul));
                break;
            }
            if (Physical.Handle != 0) break;
        }
        if (Physical.Handle == 0) throw new InvalidOperationException(_surfaceExtension == null
            ? "Vulkan: no graphics queue available." : "Vulkan: no graphics queue can present to this window.");
        Vk.GetPhysicalDeviceMemoryProperties(Physical, out _memory);

        // With a window: the swapchain.
        string[] enabled = _surfaceExtension is not null ? [KhrSwapchain.ExtensionName] : [];
        if (OperatingSystem.IsMacOS())
        {
            uint n = 0;
            Vk.EnumerateDeviceExtensionProperties(Physical, (byte*)null, &n, null);
            var extensions = new ExtensionProperties[n];
            fixed (ExtensionProperties* p = extensions)
                Vk.EnumerateDeviceExtensionProperties(Physical, (byte*)null, &n, p);
            if (extensions.Any(p => SilkMarshal.PtrToString((nint)p.ExtensionName) == "VK_KHR_portability_subset"))
                enabled = [.. enabled, "VK_KHR_portability_subset"];
        }
        if (WantRays)
        {
            uint n = 0;
            Vk.EnumerateDeviceExtensionProperties(Physical, (byte*)null, &n, null);
            var extensions = new ExtensionProperties[n];
            fixed (ExtensionProperties* p = extensions) Vk.EnumerateDeviceExtensionProperties(Physical, (byte*)null, &n, p);
            var there = extensions.Select(p => SilkMarshal.PtrToString((nint)p.ExtensionName)).ToHashSet();
            string[] rays = ["VK_KHR_deferred_host_operations", "VK_KHR_acceleration_structure", "VK_KHR_ray_query"];
            TracesRays = rays.All(there.Contains);
            if (TracesRays) enabled = [.. enabled, .. rays];
        }
        var names = (byte**)SilkMarshal.StringArrayToPtr(enabled);
        try
        {
            var priority = 1f;
            var queueInfo = new DeviceQueueCreateInfo { SType = StructureType.DeviceQueueCreateInfo, QueueFamilyIndex = Family, QueueCount = 1, PQueuePriorities = &priority };
            var deviceInfo = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo, QueueCreateInfoCount = 1, PQueueCreateInfos = &queueInfo, EnabledExtensionCount = (uint)enabled.Length, PpEnabledExtensionNames = names,
            };
            var address = new PhysicalDeviceVulkan12Features { SType = StructureType.PhysicalDeviceVulkan12Features, BufferDeviceAddress = true };
            var structures = new PhysicalDeviceAccelerationStructureFeaturesKHR { SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr, PNext = &address, AccelerationStructure = true };
            var queries = new PhysicalDeviceRayQueryFeaturesKHR { SType = StructureType.PhysicalDeviceRayQueryFeaturesKhr, PNext = &structures, RayQuery = true };
            if (TracesRays) deviceInfo.PNext = &queries;
            Device device;
            Check(Vk.CreateDevice(Physical, &deviceInfo, null, &device), "creating the device");
            Device = device;
        }
        finally { SilkMarshal.Free((nint)names); }
        Vk.GetDeviceQueue(Device, Family, 0, out Queue);
        var poolInfo = new CommandPoolCreateInfo { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = Family, Flags = CommandPoolCreateFlags.ResetCommandBufferBit };
        CommandPool pool;
        Check(Vk.CreateCommandPool(Device, &poolInfo, null, &pool), "creating a command pool");
        Pool = pool;
        if (_surfaceExtension is not null && !Vk.TryGetDeviceExtension(Instance, Device, out Swapchains)) throw new InvalidOperationException("Vulkan: no VK_KHR_swapchain.");
    }

    delegate* unmanaged<CommandBuffer, DebugUtilsLabelEXT*, void> _beginLabel;
    delegate* unmanaged<CommandBuffer, void> _endLabel;

    /// <summary>Starts a named region of commands (for GPU tools); a no-op where debug labels aren't available. End it with <see cref="EndLabel"/>.</summary>
    internal void BeginLabel(CommandBuffer commands, string name)
    {
        if (_beginLabel == null) return;
        var text = (byte*)SilkMarshal.StringToPtr(name);
        try
        {
            var label = new DebugUtilsLabelEXT { SType = StructureType.DebugUtilsLabelExt, PLabelName = text };
            _beginLabel(commands, &label);
        }
        finally { SilkMarshal.Free((nint)text); }
    }

    internal void EndLabel(CommandBuffer commands)
    {
        if (_endLabel != null) _endLabel(commands);
    }

    bool InstanceExtensionAvailable(string extension)
    {
        uint count = 0;
        Vk.EnumerateInstanceExtensionProperties((byte*)null, &count, null);
        var props = new ExtensionProperties[count];
        fixed (ExtensionProperties* p = props) Vk.EnumerateInstanceExtensionProperties((byte*)null, &count, p);
        return props.Any(p => SilkMarshal.PtrToString((nint)p.ExtensionName) == extension);
    }

    bool LayerAvailable(string layer)
    {
        uint count = 0;
        Vk.EnumerateInstanceLayerProperties(&count, null);
        var layers = new LayerProperties[count];
        fixed (LayerProperties* l = layers) Vk.EnumerateInstanceLayerProperties(&count, l);
        return layers.Any(l => SilkMarshal.PtrToString((nint)l.LayerName) == layer);
    }

    // ---------------------------------------------------------------- memory

    internal uint MemoryType(uint bits, MemoryPropertyFlags wanted)
    {
        for (var i = 0; i < _memory.MemoryTypeCount; i++)
            if ((bits & (1u << i)) != 0 && (_memory.MemoryTypes[i].PropertyFlags & wanted) == wanted) return (uint)i;
        throw new InvalidOperationException("Vulkan: no memory of the kind needed.");
    }

    /// <summary>
    /// A buffer in memory the processor writes and reads directly. <paramref name="onCard"/>: in the card's own memory the processor can also write (the small
    /// window cards without resizable BAR give), where the card reads it fastest, when there is room; else in system memory.
    /// </summary>
    internal (VkBuffer Buffer, DeviceMemory Memory) HostBuffer(ulong size, BufferUsageFlags usage, bool onCard = false)
    {
        var host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        if (onCard && TryBuffer(size, usage, host | MemoryPropertyFlags.DeviceLocalBit) is { } near) return near;
        return TryBuffer(size, usage, host) ?? throw new InvalidOperationException("Vulkan: out of memory for a buffer.");
    }

    /// <summary>A buffer only the card reads, in its own memory (filled by copying into it: usage gets TransferDst).</summary>
    internal (VkBuffer Buffer, DeviceMemory Memory) DeviceBuffer(ulong size, BufferUsageFlags usage) =>
        TryBuffer(size, usage | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit) ?? throw new InvalidOperationException("Vulkan: out of memory on the card.");

    (VkBuffer Buffer, DeviceMemory Memory)? TryBuffer(ulong size, BufferUsageFlags usage, MemoryPropertyFlags wanted)
    {
        var info = new BufferCreateInfo { SType = StructureType.BufferCreateInfo, Size = Math.Max(size, 4), Usage = usage, SharingMode = SharingMode.Exclusive };
        VkBuffer buffer;
        Check(Vk.CreateBuffer(Device, &info, null, &buffer), "creating a buffer");
        Vk.GetBufferMemoryRequirements(Device, buffer, out var needs);
        uint type;
        try { type = MemoryType(needs.MemoryTypeBits, wanted); }
        catch (InvalidOperationException)
        {
            Vk.DestroyBuffer(Device, buffer, null);
            return null;
        }
        if (!BindBuffer(buffer, type, out var memory))
        {
            Vk.DestroyBuffer(Device, buffer, null);
            return null;
        }
        return (buffer, memory);
    }

    /// <summary>Copies <paramref name="data"/> into a buffer the processor can see (coherent memory: the card sees it without flushing).</summary>
    internal void Write<T>(VkBuffer buffer, ReadOnlySpan<T> data, ulong offset = 0) where T : unmanaged
    {
        if (data.Length == 0) return;
        data.CopyTo(new Span<T>((void*)(Map(buffer) + (nint)offset), data.Length));
    }

    /// <summary>An image in the card's own memory, with a view of it, and how much memory it has.</summary>
    internal (VkImage Image, DeviceMemory Memory, ImageView View) Image(int width, int height, Format format, ImageUsageFlags usage, ImageAspectFlags aspect, uint mipLevels = 1)
    {
        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo, ImageType = ImageType.Type2D, Format = format, Extent = new Extent3D((uint)width, (uint)height, 1),
            MipLevels = mipLevels, ArrayLayers = 1, Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal, Usage = usage, SharingMode = SharingMode.Exclusive, InitialLayout = ImageLayout.Undefined,
        };
        VkImage image;
        Check(Vk.CreateImage(Device, &info, null, &image), "creating an image");
        var memory = BindImage(image, MemoryPropertyFlags.DeviceLocalBit);
        var viewInfo = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo, Image = image, ViewType = ImageViewType.Type2D, Format = format, SubresourceRange = new ImageSubresourceRange(aspect, 0, 1, 0, 1),
        };
        ImageView view;
        Check(Vk.CreateImageView(Device, &viewInfo, null, &view), "creating an image view");
        return (image, memory, view);
    }

    internal Semaphore Semaphore()
    {
        var info = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        Semaphore semaphore;
        Check(Vk.CreateSemaphore(Device, &info, null, &semaphore), "creating a semaphore");
        return semaphore;
    }

    public void Dispose()
    {
        if (Device.Handle != 0)
        {
            Vk.DeviceWaitIdle(Device);
            while (_retired.Count > 0) _retired.Dequeue().Destroy();
            FreeAllMemory();
            if (Pool.Handle != 0) Vk.DestroyCommandPool(Device, Pool, null);
            Vk.DestroyDevice(Device, null);
            Device = default;
        }
        if (Instance.Handle != 0)
        {
            if (Surface.Handle != 0) _surfaceExtension?.DestroySurface(Instance, Surface, null);
            Vk.DestroyInstance(Instance, null);
            Instance = default;
        }
    }
}

/// <summary>
/// What a window gives Vulkan to draw on it: the instance extensions its surface needs, and the surface, made once the instance exists (from the instance's
/// handle; its own handle back). Silk.NET's IVkSurface supplies both; it is kept out of this project so the backend needs no windowing library.
/// </summary>
public sealed class VkWindowSurface(IReadOnlyList<string> instanceExtensions, Func<nint, ulong> create)
{
    public IReadOnlyList<string> InstanceExtensions { get; } = instanceExtensions;
    internal ulong Create(nint instance) => create(instance);
}
