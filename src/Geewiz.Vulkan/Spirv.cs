using System.Text;

namespace Geewiz.Vulkan;

/// <summary>A number in a shader's uniform block: where it is and what shape (a scalar, vector or matrix; an array of them when <see cref="Length"/> is above 0).</summary>
public readonly record struct SpirvMember(string Name, int Offset, SpirvScalar Scalar, int Rows, int Columns, int MatrixStride, int Length, int ArrayStride)
{
    /// <summary>How many bytes it spans.</summary>
    public int Size => Length > 0 ? Length * ArrayStride : Columns > 1 ? Columns * MatrixStride : Rows * 4;
}

public enum SpirvScalar { Float, Int, Uint, Bool }

/// <summary>A texture a shader reads: its name, binding, and kind (2D, 3D or cube; layered; a depth comparison), and how many when it is an array.</summary>
public readonly record struct SpirvSampler(string Name, int Binding, SpirvDim Dim, bool Arrayed, bool Depth, int Count);

public enum SpirvDim { D1 = 0, D2 = 1, D3 = 2, Cube = 3 }

/// <summary>
/// A shader stage compiled to SPIR-V, read for what the Vulkan backend needs: the default uniform block (made by glslang's relaxed Vulkan rules from the loose
/// uniforms the OpenGL shaders declare), the textures and their bindings, and the inputs' and outputs' locations. Bindings and locations can be rewritten in place,
/// so the vertex and fragment stages compiled apart agree with each other.
/// </summary>
public sealed class SpirvModule
{
    const int OpName = 5, OpMemberName = 6, OpTypeBool = 20, OpTypeInt = 21, OpTypeFloat = 22, OpTypeVector = 23, OpTypeMatrix = 24, OpTypeImage = 25,
        OpTypeSampledImage = 27, OpTypeArray = 28, OpTypeStruct = 30, OpTypePointer = 32, OpConstant = 43, OpVariable = 59, OpDecorate = 71, OpMemberDecorate = 72;
    const int DecorationArrayStride = 6, DecorationMatrixStride = 7, DecorationLocation = 30, DecorationBinding = 33, DecorationDescriptorSet = 34, DecorationOffset = 35;
    const int StorageUniformConstant = 0, StorageInput = 1, StorageUniform = 2, StorageOutput = 3, StorageBuffer = 12;
    const int DecorationBufferBlock = 3;

    readonly uint[] _words;
    readonly Dictionary<uint, string> _names = [];
    readonly Dictionary<(uint, uint), string> _memberNames = [];
    readonly Dictionary<uint, uint[]> _types = [];          // id → the type instruction's words (opcode first)
    readonly Dictionary<uint, uint> _constants = [];
    readonly Dictionary<uint, int> _bindingWord = [], _setWord = [], _locationWord = [];
    readonly Dictionary<uint, int> _arrayStrides = [];
    readonly Dictionary<(uint, uint), int> _offsets = [], _matrixStrides = [];
    readonly List<(uint Id, uint Type, int Storage)> _variables = [];
    readonly HashSet<uint> _bufferBlocks = [];

    /// <summary>The default uniform block's members by name (none when the stage reads no loose uniforms), its size, and the variable that holds it.</summary>
    public IReadOnlyDictionary<string, SpirvMember> Members { get; private set; } = new Dictionary<string, SpirvMember>();
    public int BlockSize { get; private set; }
    uint _blockVariable;
    public bool HasBlock => _blockVariable != 0;

    /// <summary>Whether the stage reads a storage buffer (the clustered lights: see Shaders.ClusterCode). One at most.</summary>
    public bool HasStorage => _storageVariable != 0;
    uint _storageVariable;

    public IReadOnlyList<SpirvSampler> Samplers { get; private set; } = [];
    readonly Dictionary<string, uint> _samplerIds = [];

    /// <summary>The stage's inputs and outputs that have locations, by name.</summary>
    public IReadOnlyDictionary<string, int> Inputs => Locations(StorageInput);
    public IReadOnlyDictionary<string, int> Outputs => Locations(StorageOutput);

    public SpirvModule(byte[] code)
    {
        if (code.Length < 20 || code.Length % 4 != 0) throw new InvalidOperationException("Not SPIR-V: the wrong size.");
        _words = new uint[code.Length / 4];
        Buffer.BlockCopy(code, 0, _words, 0, code.Length);
        if (_words[0] != 0x07230203) throw new InvalidOperationException("Not SPIR-V: no magic number.");
        Read();
    }

    /// <summary>The (possibly rewritten) code, to make a shader module from.</summary>
    public byte[] Code
    {
        get
        {
            var bytes = new byte[_words.Length * 4];
            Buffer.BlockCopy(_words, 0, bytes, 0, bytes.Length);
            return bytes;
        }
    }

    static string StringAt(uint[] words, int start, int end)
    {
        var bytes = new List<byte>();
        for (var i = start; i < end; i++)
            for (var b = 0; b < 4; b++)
            {
                var c = (byte)(words[i] >> (b * 8));
                if (c == 0) return Encoding.UTF8.GetString([.. bytes]);
                bytes.Add(c);
            }
        return Encoding.UTF8.GetString([.. bytes]);
    }

    void Read()
    {
        for (var at = 5; at < _words.Length;)
        {
            var count = (int)(_words[at] >> 16);
            var op = (int)(_words[at] & 0xFFFF);
            if (count == 0) throw new InvalidOperationException("Broken SPIR-V: an empty instruction.");
            var end = at + count;
            switch (op)
            {
                case OpName: _names[_words[at + 1]] = StringAt(_words, at + 2, end); break;
                case OpMemberName: _memberNames[(_words[at + 1], _words[at + 2])] = StringAt(_words, at + 3, end); break;
                case OpTypeBool or OpTypeInt or OpTypeFloat or OpTypeVector or OpTypeMatrix or OpTypeImage or OpTypeSampledImage or OpTypeArray or OpTypeStruct or OpTypePointer:
                    var type = _words[at..end];
                    type[0] = (uint)op;   // the opcode alone (the first word also holds the length)
                    _types[_words[at + 1]] = type;
                    break;
                case OpConstant: _constants[_words[at + 2]] = _words[at + 3]; break;
                case OpVariable: _variables.Add((_words[at + 2], _words[at + 1], (int)_words[at + 3])); break;
                case OpDecorate:
                    var target = _words[at + 1];
                    switch ((int)_words[at + 2])
                    {
                        case DecorationBinding: _bindingWord[target] = at + 3; break;
                        case DecorationDescriptorSet: _setWord[target] = at + 3; break;
                        case DecorationLocation: _locationWord[target] = at + 3; break;
                        case DecorationArrayStride: _arrayStrides[target] = (int)_words[at + 3]; break;
                        case DecorationBufferBlock: _bufferBlocks.Add(target); break;
                    }
                    break;
                case OpMemberDecorate:
                    var key = (_words[at + 1], _words[at + 2]);
                    if (_words[at + 3] == DecorationOffset) _offsets[key] = (int)_words[at + 4];
                    else if (_words[at + 3] == DecorationMatrixStride) _matrixStrides[key] = (int)_words[at + 4];
                    break;
            }
            at = end;
        }

        var samplers = new List<SpirvSampler>();
        foreach (var (id, pointer, storage) in _variables)
        {
            var pointee = _types[pointer][3];
            if (storage == StorageBuffer || storage == StorageUniform && _bufferBlocks.Contains(pointee))
            {
                // A storage buffer (SPIR-V 1.0 says so with BufferBlock on a uniform; later versions with its own storage class).
                if (_storageVariable != 0) throw new InvalidOperationException("The shader declares more than one storage buffer: not supported yet.");
                _storageVariable = id;
            }
            else if (storage == StorageUniform && _types[pointee][0] == OpTypeStruct)
            {
                if (_blockVariable != 0) throw new InvalidOperationException("The shader declares a uniform block of its own: not supported yet.");
                _blockVariable = id;
                ReadBlock(pointee);
            }
            else if (storage == StorageUniformConstant)
            {
                var (type, length) = Unarray(pointee);
                if (_types[type][0] != OpTypeSampledImage) continue;
                var image = _types[_types[type][2]];
                var name = _names.GetValueOrDefault(id, $"_{id}");
                samplers.Add(new SpirvSampler(name, _bindingWord.TryGetValue(id, out var w) ? (int)_words[w] : -1, (SpirvDim)image[3], image[5] == 1, image[4] == 1, Math.Max(length, 1)));
                _samplerIds[name] = id;
            }
        }
        Samplers = samplers;
    }

    (uint Type, int Length) Unarray(uint type) =>
        _types[type][0] == OpTypeArray ? (_types[type][2], (int)_constants[_types[type][3]]) : (type, 0);

    void ReadBlock(uint structType)
    {
        var members = new Dictionary<string, SpirvMember>();
        var words = _types[structType];
        var size = 0;
        for (var m = 0u; m < words.Length - 2; m++)
        {
            var name = _memberNames.GetValueOrDefault((structType, m), $"_{m}");
            var (type, length) = Unarray(words[2 + m]);
            var stride = length > 0 ? _arrayStrides.GetValueOrDefault(words[2 + m]) : 0;
            var (scalar, rows, columns) = Shape(type);
            var member = new SpirvMember(name, _offsets.GetValueOrDefault((structType, m)), scalar, rows, columns, _matrixStrides.GetValueOrDefault((structType, m), 16), length, stride);
            members[name] = member;
            size = Math.Max(size, member.Offset + member.Size);
        }
        Members = members;
        BlockSize = (size + 15) & ~15;
    }

    (SpirvScalar Scalar, int Rows, int Columns) Shape(uint type)
    {
        var t = _types[type];
        switch (t[0])
        {
            case OpTypeFloat: return (SpirvScalar.Float, 1, 1);
            case OpTypeInt: return (t[3] == 1 ? SpirvScalar.Int : SpirvScalar.Uint, 1, 1);
            case OpTypeBool: return (SpirvScalar.Bool, 1, 1);
            case OpTypeVector:
                var (scalar, _, _) = Shape(t[2]);
                return (scalar, (int)t[3], 1);
            case OpTypeMatrix:
                var (s, rows, _) = Shape(t[2]);
                return (s, rows, (int)t[3]);
            default: throw new InvalidOperationException($"A uniform of a kind not supported yet (SPIR-V op {t[0]}).");
        }
    }

    Dictionary<string, int> Locations(int storage)
    {
        var found = new Dictionary<string, int>();
        foreach (var (id, _, s) in _variables)
            if (s == storage && _locationWord.TryGetValue(id, out var w) && _names.TryGetValue(id, out var name)) found[name] = (int)_words[w];
        return found;
    }

    /// <summary>Puts the uniform block at <paramref name="binding"/> of set 0.</summary>
    public void BindBlock(int binding)
    {
        if (_blockVariable == 0) return;
        Rebind(_blockVariable, binding);
    }

    /// <summary>Puts the storage buffer at <paramref name="binding"/> of set 0.</summary>
    public void BindStorage(int binding)
    {
        if (_storageVariable == 0) return;
        Rebind(_storageVariable, binding);
    }

    /// <summary>Puts the texture <paramref name="name"/> at <paramref name="binding"/> of set 0.</summary>
    public void BindSampler(string name, int binding)
    {
        Rebind(_samplerIds[name], binding);
        Samplers = Samplers.Select(s => s.Name == name ? s with { Binding = binding } : s).ToList();
    }

    void Rebind(uint id, int binding)
    {
        if (!_bindingWord.TryGetValue(id, out var b) || !_setWord.TryGetValue(id, out var s)) throw new InvalidOperationException("A resource without a binding to change.");
        _words[b] = (uint)binding;
        _words[s] = 0;
    }

    /// <summary>Moves the input <paramref name="name"/> to <paramref name="location"/> (to meet the vertex stage's output of the same name).</summary>
    public void LocateInput(string name, int location)
    {
        foreach (var (id, _, s) in _variables)
            if (s == StorageInput && _names.GetValueOrDefault(id) == name && _locationWord.TryGetValue(id, out var w)) _words[w] = (uint)location;
    }
}

/// <summary>
/// A shader stage's uniform block being filled for one draw, by name, the way OpenGL's glUniform calls take values: floats packed tight, matrices column by column
/// (System.Numerics' memory order, as the OpenGL renderer passes them), arrays from element <c>start</c>. Names the stage doesn't have are passed over, as OpenGL does.
/// </summary>
public sealed class SpirvBlockWriter(SpirvModule module)
{
    public readonly byte[] Data = new byte[Math.Max(module.BlockSize, 16)];

    public void Set(string name, ReadOnlySpan<float> values, int start = 0)
    {
        if (module.Members.TryGetValue(name, out var m)) Write(Data, m, values, start);
    }

    /// <summary>Writes <paramref name="values"/> into the member <paramref name="m"/> of a block held anywhere (a copy of a template in the frame's memory, say).</summary>
    public static void Write(Span<byte> span, in SpirvMember m, ReadOnlySpan<float> values, int start = 0)
    {
        var perElement = m.Rows * m.Columns;
        var elements = Math.Max(m.Length, 1);
        for (var e = 0; e * perElement < values.Length && start + e < elements; e++)
        {
            var element = m.Offset + (start + e) * m.ArrayStride;
            for (var c = 0; c < m.Columns; c++)
                for (var r = 0; r < m.Rows; r++)
                {
                    var i = e * perElement + c * m.Rows + r;
                    if (i >= values.Length) return;
                    var at = element + c * m.MatrixStride + r * 4;
                    if (at + 4 > span.Length) return;
                    var v = values[i];
                    switch (m.Scalar)
                    {
                        case SpirvScalar.Float: BitConverter.TryWriteBytes(span[at..], v); break;
                        case SpirvScalar.Int: BitConverter.TryWriteBytes(span[at..], (int)MathF.Round(v)); break;
                        default: BitConverter.TryWriteBytes(span[at..], (uint)Math.Max(0, MathF.Round(v))); break;
                    }
                }
        }
    }

    public bool Has(string name) => module.Members.ContainsKey(name);
}
