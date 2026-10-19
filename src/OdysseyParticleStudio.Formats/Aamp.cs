using System.Buffers.Binary;
using System.Text;

namespace OdysseyParticleStudio.Formats;

/// <summary>A parameter of an AAMP object: its type and raw value bytes.</summary>
public sealed record AampParameter(uint Hash, int Type, ReadOnlyMemory<byte> Value)
{
    public const int Bool = 0, Float = 1, Int = 2, Vec2 = 3, Vec3 = 4, Vec4 = 5, Color = 6, Curve1 = 9, Curve4 = 12;

    public bool AsBool() => BinaryPrimitives.ReadUInt32LittleEndian(Value.Span) != 0;
    public float AsFloat() => BinaryPrimitives.ReadSingleLittleEndian(Value.Span);
    public int AsInt() => BinaryPrimitives.ReadInt32LittleEndian(Value.Span);

    public float[] AsFloats(int count)
    {
        var values = new float[count];
        for (int i = 0; i < count; i++)
            values[i] = BinaryPrimitives.ReadSingleLittleEndian(Value.Span[(i * 4)..]);
        return values;
    }
}

/// <summary>An AAMP parameter object: parameters by name hash.</summary>
public sealed class AampObject(uint hash, IReadOnlyDictionary<uint, AampParameter> parameters)
{
    public uint Hash { get; } = hash;
    public IReadOnlyDictionary<uint, AampParameter> Parameters { get; } = parameters;

    public AampParameter? Find(string name) => Parameters.GetValueOrDefault(Aamp.HashName(name));
}

/// <summary>
/// Reader for agl parameter archives (AAMP v2, little endian: .bagl* files): a tree of lists holding objects of
/// parameters, all keyed by the CRC32 of their names.
/// </summary>
public sealed class Aamp
{
    public required IReadOnlyList<AampObject> Objects { get; init; }

    public AampObject? FindObject(string name) => Objects.FirstOrDefault(o => o.Hash == HashName(name));

    /// <summary>CRC32 (IEEE, as zlib) of the UTF-8 name.</summary>
    public static uint HashName(string name)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in Encoding.UTF8.GetBytes(name))
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++)
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    public static bool IsAamp(ReadOnlySpan<byte> data) => data.Length > 0x30 && data[..4].SequenceEqual("AAMP"u8);

    /// <summary>Reads every object in the archive (the tree flattened, depth first).</summary>
    public static Aamp Read(ReadOnlyMemory<byte> data)
    {
        var span = data.Span;
        if (!IsAamp(span))
            throw new InvalidDataException("Not an AAMP file.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(span[4..]) != 2)
            throw new InvalidDataException("Only AAMP version 2 is supported.");
        int root = 0x30 + BinaryPrimitives.ReadInt32LittleEndian(span[0x14..]);
        var objects = new List<AampObject>();
        ReadList(data, root, objects, 0);
        return new Aamp { Objects = objects };
    }

    private static void ReadList(ReadOnlyMemory<byte> data, int offset, List<AampObject> objects, int depth)
    {
        var span = data.Span;
        if (depth > 32 || offset < 0 || offset + 12 > span.Length)
            throw new InvalidDataException("AAMP list out of range.");
        uint lists = BinaryPrimitives.ReadUInt32LittleEndian(span[(offset + 4)..]);
        uint objs = BinaryPrimitives.ReadUInt32LittleEndian(span[(offset + 8)..]);
        int objectsAt = offset + (int)(objs & 0xFFFF) * 4;
        for (int i = 0; i < (int)(objs >> 16); i++)
        {
            int o = objectsAt + i * 8;
            uint hash = BinaryPrimitives.ReadUInt32LittleEndian(span[o..]);
            uint word = BinaryPrimitives.ReadUInt32LittleEndian(span[(o + 4)..]);
            int paramsAt = o + (int)(word & 0xFFFF) * 4;
            var parameters = new Dictionary<uint, AampParameter>();
            for (int j = 0; j < (int)(word >> 16); j++)
            {
                int p = paramsAt + j * 8;
                uint paramHash = BinaryPrimitives.ReadUInt32LittleEndian(span[p..]);
                uint paramWord = BinaryPrimitives.ReadUInt32LittleEndian(span[(p + 4)..]);
                int valueAt = p + (int)(paramWord & 0xFFFFFF) * 4;
                if (valueAt < 0 || valueAt >= span.Length)
                    throw new InvalidDataException("AAMP parameter out of range.");
                parameters[paramHash] = new AampParameter(paramHash, (int)(paramWord >> 24), data[valueAt..]);
            }
            objects.Add(new AampObject(hash, parameters));
        }
        int listsAt = offset + (int)(lists & 0xFFFF) * 4;
        for (int i = 0; i < (int)(lists >> 16); i++)
            ReadList(data, listsAt + i * 12, objects, depth + 1);
    }
}
