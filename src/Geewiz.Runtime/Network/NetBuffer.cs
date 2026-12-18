using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Geewiz;

/// <summary>Writes a network message: numbers little-endian, text as UTF-8 with its length first.</summary>
public sealed class NetWriter
{
    byte[] _bytes = new byte[256];
    public int Length { get; private set; }

    public ReadOnlySpan<byte> Span => _bytes.AsSpan(0, Length);
    public void Clear() => Length = 0;

    Span<byte> Take(int n)
    {
        if (Length + n > _bytes.Length) Array.Resize(ref _bytes, Math.Max(_bytes.Length * 2, Length + n));
        var span = _bytes.AsSpan(Length, n);
        Length += n;
        return span;
    }

    public void Byte(byte v) => Take(1)[0] = v;
    public void Bool(bool v) => Byte(v ? (byte)1 : (byte)0);
    public void UShort(ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(Take(2), v);
    public void Int(int v) => BinaryPrimitives.WriteInt32LittleEndian(Take(4), v);
    public void UInt(uint v) => BinaryPrimitives.WriteUInt32LittleEndian(Take(4), v);
    public void Long(long v) => BinaryPrimitives.WriteInt64LittleEndian(Take(8), v);
    public void Float(float v) => BinaryPrimitives.WriteSingleLittleEndian(Take(4), v);
    public void Double(double v) => BinaryPrimitives.WriteDoubleLittleEndian(Take(8), v);
    public void Vector3(Vector3 v) { Float(v.X); Float(v.Y); Float(v.Z); }

    public void String(string? v)
    {
        if (v is null) { Int(-1); return; }
        var n = Encoding.UTF8.GetByteCount(v);
        Int(n);
        Encoding.UTF8.GetBytes(v, Take(n));
    }

    public void Bytes(ReadOnlySpan<byte> v)
    {
        Int(v.Length);
        v.CopyTo(Take(v.Length));
    }
}

/// <summary>Reads what a <see cref="NetWriter"/> wrote; reading past the end throws <see cref="FormatException"/> (a bad or cut-off message).</summary>
public sealed class NetReader(byte[] bytes, int start = 0)
{
    int _at = start;
    public bool AtEnd => _at >= bytes.Length;

    ReadOnlySpan<byte> Take(int n)
    {
        if (n < 0 || _at + n > bytes.Length) throw new FormatException("a network message ended too soon");
        var span = bytes.AsSpan(_at, n);
        _at += n;
        return span;
    }

    public byte Byte() => Take(1)[0];
    public bool Bool() => Byte() != 0;
    public ushort UShort() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public uint UInt() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public long Long() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));
    public float Float() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    public double Double() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));
    public Vector3 Vector3() => new(Float(), Float(), Float());

    public string? String()
    {
        var n = Int();
        return n < 0 ? null : Encoding.UTF8.GetString(Take(n));
    }

    public byte[] Bytes() => Take(Int()).ToArray();
}

/// <summary>
/// The values a synced field or an RPC argument can hold: bool, whole numbers, float, double, string, the vectors (and their Int forms), Quaternion,
/// Color, enums, Guid, and an object (<see cref="Entity"/>) that is networked, sent as its network id.
/// </summary>
public static class NetValues
{
    public static bool CanSend(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsEnum || t == typeof(Entity) || Kinds.ContainsKey(t);
    }

    static readonly Dictionary<Type, byte> Kinds = new()
    {
        [typeof(bool)] = 1, [typeof(byte)] = 2, [typeof(short)] = 3, [typeof(int)] = 4, [typeof(long)] = 5, [typeof(float)] = 6, [typeof(double)] = 7,
        [typeof(string)] = 8, [typeof(Vector2)] = 9, [typeof(Vector3)] = 10, [typeof(Vector4)] = 11, [typeof(Quaternion)] = 12, [typeof(Color)] = 13,
        [typeof(Guid)] = 14, [typeof(Vector2Int)] = 15, [typeof(Vector3Int)] = 16, [typeof(uint)] = 17,
    };

    /// <summary>Writes <paramref name="value"/> as a <paramref name="type"/> (null for a missing object or text).</summary>
    public static void Write(NetWriter w, Type type, object? value, Func<Entity, uint> idOf)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t != type) { w.Bool(value is not null); if (value is null) return; }
        switch (value)
        {
            case Entity e: w.UInt(idOf(e)); return;
            case null when t == typeof(Entity): w.UInt(0); return;
            case null when t == typeof(string): w.String(null); return;
        }
        if (t.IsEnum) { w.Long(Convert.ToInt64(value)); return; }
        switch (value)
        {
            case bool v: w.Bool(v); break;
            case byte v: w.Byte(v); break;
            case short v: w.Int(v); break;
            case int v: w.Int(v); break;
            case uint v: w.UInt(v); break;
            case long v: w.Long(v); break;
            case float v: w.Float(v); break;
            case double v: w.Double(v); break;
            case string v: w.String(v); break;
            case Vector2 v: w.Float(v.X); w.Float(v.Y); break;
            case Vector3 v: w.Vector3(v); break;
            case Vector4 v: w.Float(v.X); w.Float(v.Y); w.Float(v.Z); w.Float(v.W); break;
            case Quaternion v: w.Float(v.X); w.Float(v.Y); w.Float(v.Z); w.Float(v.W); break;
            case Color v: w.Float(v.R); w.Float(v.G); w.Float(v.B); w.Float(v.A); break;
            case Guid v: w.String(v.ToString()); break;
            case Vector2Int v: w.Int(v.X); w.Int(v.Y); break;
            case Vector3Int v: w.Int(v.X); w.Int(v.Y); w.Int(v.Z); break;
            default: throw new NotSupportedException($"{type.Name} can't be sent over the network");
        }
    }

    public static object? Read(NetReader r, Type type, Func<uint, Entity?> entityOf)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t != type && !r.Bool()) return null;
        if (t == typeof(Entity)) { var id = r.UInt(); return id == 0 ? null : entityOf(id); }
        if (t.IsEnum) return Enum.ToObject(t, r.Long());
        return Kinds.GetValueOrDefault(t) switch
        {
            1 => r.Bool(),
            2 => r.Byte(),
            3 => (short)r.Int(),
            4 => r.Int(),
            5 => r.Long(),
            6 => r.Float(),
            7 => r.Double(),
            8 => r.String(),
            9 => new Vector2(r.Float(), r.Float()),
            10 => r.Vector3(),
            11 => new Vector4(r.Float(), r.Float(), r.Float(), r.Float()),
            12 => new Quaternion(r.Float(), r.Float(), r.Float(), r.Float()),
            13 => new Color(r.Float(), r.Float(), r.Float(), r.Float()),
            14 => Guid.Parse(r.String() ?? Guid.Empty.ToString()),
            15 => new Vector2Int(r.Int(), r.Int()),
            16 => new Vector3Int(r.Int(), r.Int(), r.Int()),
            17 => r.UInt(),
            _ => throw new NotSupportedException($"{type.Name} can't be sent over the network"),
        };
    }
}
