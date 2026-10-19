using System.Buffers.Binary;
using System.Text;

namespace OdysseyParticleStudio.Formats;

/// <summary>A file stored in a SARC archive. <see cref="Data"/> is a view into the archive buffer.</summary>
public sealed record SarcEntry(string Name, uint NameHash, ReadOnlyMemory<byte> Data);

/// <summary>Read-only SARC archive (both byte orders).</summary>
public sealed class SarcArchive
{
    private readonly Dictionary<string, SarcEntry> _byName;

    public IReadOnlyList<SarcEntry> Entries { get; }
    public bool IsBigEndian { get; }

    private SarcArchive(List<SarcEntry> entries, bool bigEndian)
    {
        Entries = entries;
        IsBigEndian = bigEndian;
        _byName = new Dictionary<string, SarcEntry>(StringComparer.Ordinal);
        foreach (var e in entries)
            _byName.TryAdd(e.Name, e);
    }

    public SarcEntry? Find(string name) => _byName.GetValueOrDefault(name);

    public static bool IsSarc(ReadOnlySpan<byte> data) =>
        data.Length >= 0x14 && data[0] == 'S' && data[1] == 'A' && data[2] == 'R' && data[3] == 'C';

    /// <summary>Opens a SARC from raw bytes; Yaz0-compressed input (.szs) is decompressed first.</summary>
    public static SarcArchive Read(byte[] data)
    {
        data = Yaz0.DecompressIfNeeded(data);
        if (!IsSarc(data))
            throw new InvalidDataException("Not a SARC archive.");

        var span = data.AsSpan();
        bool be = span[6] == 0xFE && span[7] == 0xFF;
        uint U32(int o) => be ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(o)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(o));
        ushort U16(int o) => be ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(o)) : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o));

        int headerSize = U16(4);
        uint dataStart = U32(0x0C);

        int sfat = headerSize;
        if (span[sfat] != 'S' || span[sfat + 1] != 'F' || span[sfat + 2] != 'A' || span[sfat + 3] != 'T')
            throw new InvalidDataException("SARC is missing its SFAT block.");
        int sfatHeaderSize = U16(sfat + 4);
        int nodeCount = U16(sfat + 6);
        int nodes = sfat + sfatHeaderSize;

        int sfnt = nodes + nodeCount * 0x10;
        int sfntHeaderSize = U16(sfnt + 4);
        int names = sfnt + sfntHeaderSize;

        var entries = new List<SarcEntry>(nodeCount);
        for (int i = 0; i < nodeCount; i++)
        {
            int n = nodes + i * 0x10;
            uint hash = U32(n);
            uint attributes = U32(n + 4);
            uint start = U32(n + 8);
            uint end = U32(n + 12);

            string name;
            if ((attributes & 0x01000000) != 0)
            {
                int nameOffset = names + (int)(attributes & 0xFFFF) * 4;
                int terminator = span[nameOffset..].IndexOf((byte)0);
                name = Encoding.UTF8.GetString(span.Slice(nameOffset, terminator));
            }
            else
            {
                name = $"0x{hash:X8}.bin";
            }

            entries.Add(new SarcEntry(name, hash, data.AsMemory((int)(dataStart + start), (int)(end - start))));
        }
        return new SarcArchive(entries, be);
    }

    public static SarcArchive Open(string path) => Read(File.ReadAllBytes(path));
}
