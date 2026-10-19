using System.Buffers.Binary;
using System.Text;

namespace OdysseyParticleStudio.Formats;

/// <summary>
/// Read-only BYML (v1–v7, either byte order) parser.
/// Hashes become <see cref="Dictionary{TKey,TValue}"/> with string keys, arrays become <see cref="List{T}"/>,
/// and leaves become string / bool / int / uint / float / long / ulong / double / byte[] / null.
/// </summary>
public sealed class BymlReader
{
    private const byte TypeString = 0xA0, TypeBinary = 0xA1, TypeBinaryAligned = 0xA2;
    private const byte TypeArray = 0xC0, TypeHash = 0xC1, TypeStringTable = 0xC2;
    private const byte TypeBool = 0xD0, TypeInt = 0xD1, TypeFloat = 0xD2, TypeUInt = 0xD3;
    private const byte TypeInt64 = 0xD4, TypeUInt64 = 0xD5, TypeDouble = 0xD6, TypeNull = 0xFF;

    private readonly byte[] _data;
    private readonly bool _be;
    private readonly string[] _keys;
    private readonly string[] _strings;

    public int Version { get; }
    public bool IsBigEndian => _be;
    public object? Root { get; }

    private BymlReader(byte[] data)
    {
        _data = data;
        if (data.Length < 8 || !((data[0] == 'Y' && data[1] == 'B') || (data[0] == 'B' && data[1] == 'Y')))
            throw new InvalidDataException("Not a BYML file.");
        _be = data[0] == 'B';
        Version = U16(2);

        int keyTable = (int)U32(4);
        int stringTable = (int)U32(8);
        int rootOffset = (int)U32(Version == 1 ? 16 : 12);

        _keys = keyTable != 0 ? ReadStringTable(keyTable) : [];
        _strings = stringTable != 0 ? ReadStringTable(stringTable) : [];
        Root = rootOffset != 0 && rootOffset < data.Length ? ReadContainer(rootOffset) : null;
    }

    public static object? Parse(byte[] data) => new BymlReader(data).Root;
    public static BymlReader Read(byte[] data) => new(data);

    private ushort U16(int o) => _be ? BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(o)) : BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(o));
    private uint U32(int o) => _be ? BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(o)) : BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(o));
    private ulong U64(int o) => _be ? BinaryPrimitives.ReadUInt64BigEndian(_data.AsSpan(o)) : BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(o));
    private int U24(int o) => _be ? _data[o] << 16 | _data[o + 1] << 8 | _data[o + 2] : _data[o] | _data[o + 1] << 8 | _data[o + 2] << 16;

    private string[] ReadStringTable(int offset)
    {
        if (_data[offset] != TypeStringTable)
            throw new InvalidDataException($"Expected a BYML string table at 0x{offset:X}.");
        int count = U24(offset + 1);
        var result = new string[count];
        for (int i = 0; i < count; i++)
        {
            int start = offset + (int)U32(offset + 4 + i * 4);
            int length = _data.AsSpan(start).IndexOf((byte)0);
            result[i] = Encoding.UTF8.GetString(_data, start, length);
        }
        return result;
    }

    private object ReadContainer(int offset) => _data[offset] switch
    {
        TypeArray => ReadArray(offset),
        TypeHash => ReadHash(offset),
        var t => throw new InvalidDataException($"Unexpected BYML container type 0x{t:X2} at 0x{offset:X}."),
    };

    private List<object?> ReadArray(int offset)
    {
        int count = U24(offset + 1);
        int values = offset + 4 + ((count + 3) & ~3);
        var list = new List<object?>(count);
        for (int i = 0; i < count; i++)
            list.Add(ReadValue(_data[offset + 4 + i], values + i * 4));
        return list;
    }

    private Dictionary<string, object?> ReadHash(int offset)
    {
        int count = U24(offset + 1);
        var hash = new Dictionary<string, object?>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            int entry = offset + 4 + i * 8;
            string key = _keys[U24(entry)];
            hash[key] = ReadValue(_data[entry + 3], entry + 4);
        }
        return hash;
    }

    private object? ReadValue(byte type, int valueOffset)
    {
        uint raw = U32(valueOffset);
        return type switch
        {
            TypeString => _strings[raw],
            TypeArray or TypeHash => ReadContainer((int)raw),
            TypeBinary or TypeBinaryAligned => _data.AsSpan((int)raw + 4, (int)U32((int)raw)).ToArray(),
            TypeBool => raw != 0,
            TypeInt => (int)raw,
            TypeFloat => BitConverter.UInt32BitsToSingle(raw),
            TypeUInt => raw,
            TypeInt64 => (long)U64((int)raw),
            TypeUInt64 => U64((int)raw),
            TypeDouble => BitConverter.UInt64BitsToDouble(U64((int)raw)),
            TypeNull => null,
            _ => throw new InvalidDataException($"Unknown BYML value type 0x{type:X2}."),
        };
    }
}

/// <summary>Convenience accessors for parsed BYML trees.</summary>
public static class BymlExtensions
{
    public static string? GetString(this IReadOnlyDictionary<string, object?> hash, string key) =>
        hash.TryGetValue(key, out var v) ? v as string : null;

    public static float? GetFloat(this IReadOnlyDictionary<string, object?> hash, string key) =>
        hash.TryGetValue(key, out var v) ? v switch
        {
            float f => f,
            int i => i,
            uint u => u,
            double d => (float)d,
            _ => null,
        } : null;

    public static int? GetInt(this IReadOnlyDictionary<string, object?> hash, string key) =>
        hash.TryGetValue(key, out var v) ? v switch
        {
            int i => i,
            uint u => (int)u,
            long l => (int)l,
            _ => null,
        } : null;

    public static bool? GetBool(this IReadOnlyDictionary<string, object?> hash, string key) =>
        hash.TryGetValue(key, out var v) && v is bool b ? b : null;

    public static IReadOnlyList<object?> GetList(this IReadOnlyDictionary<string, object?> hash, string key) =>
        hash.TryGetValue(key, out var v) && v is List<object?> list ? list : [];

    public static IReadOnlyDictionary<string, object?>? GetHash(this IReadOnlyDictionary<string, object?> hash, string key) =>
        hash.TryGetValue(key, out var v) ? v as Dictionary<string, object?> : null;

    public static IEnumerable<IReadOnlyDictionary<string, object?>> Hashes(this IReadOnlyList<object?> list) =>
        list.OfType<Dictionary<string, object?>>();
}
