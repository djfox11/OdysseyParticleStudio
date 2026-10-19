using System.Buffers.Binary;
using System.Text;
using OdysseyParticleStudio.Formats;
using Xunit;

namespace OdysseyParticleStudio.Tests;

public class Yaz0Tests
{
    private static byte[] Stream(int size, params byte[] payload)
    {
        var data = new byte[16 + payload.Length];
        "Yaz0"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), (uint)size);
        payload.CopyTo(data, 16);
        return data;
    }

    [Fact]
    public void DecodesLiteralsAndShortBackReference()
    {
        // Two literals, then "copy 6 bytes from distance 2": ABABABAB
        var data = Stream(8, 0b1100_0000, (byte)'A', (byte)'B', 0x40, 0x01);
        Assert.Equal("ABABABAB", Encoding.ASCII.GetString(Yaz0.Decompress(data)));
    }

    [Fact]
    public void DecodesLongBackReference()
    {
        // One literal, then a 3-byte back-reference: length = 0x12 + 2 = 20, distance 1.
        var data = Stream(21, 0b1000_0000, (byte)'z', 0x00, 0x00, 0x02);
        Assert.Equal(new string('z', 21), Encoding.ASCII.GetString(Yaz0.Decompress(data)));
    }

    [Fact]
    public void PassesThroughUncompressedData()
    {
        byte[] raw = [1, 2, 3];
        Assert.Same(raw, Yaz0.DecompressIfNeeded(raw));
    }
}

public class SarcTests
{
    /// <summary>Builds a little-endian SARC with named files (names padded to 4 bytes, data unaligned).</summary>
    internal static byte[] BuildSarc(params (string Name, byte[] Data)[] files)
    {
        var names = new MemoryStream();
        var nameOffsets = new List<int>();
        foreach (var f in files)
        {
            nameOffsets.Add((int)names.Length / 4);
            names.Write(Encoding.UTF8.GetBytes(f.Name + "\0"));
            while (names.Length % 4 != 0) names.WriteByte(0);
        }

        int sfatSize = 0x0C + files.Length * 0x10;
        int dataStart = 0x14 + sfatSize + 0x08 + (int)names.Length;
        var output = new MemoryStream();
        var w = new BinaryWriter(output);
        w.Write("SARC"u8); w.Write((ushort)0x14); w.Write((ushort)0xFEFF); w.Write(0); w.Write(dataStart); w.Write(0x0100);
        w.Write("SFAT"u8); w.Write((ushort)0x0C); w.Write((ushort)files.Length); w.Write(0x65);
        int cursor = 0;
        for (int i = 0; i < files.Length; i++)
        {
            w.Write((uint)i); w.Write(0x01000000 | nameOffsets[i]); w.Write(cursor); w.Write(cursor + files[i].Data.Length);
            cursor += files[i].Data.Length;
        }
        w.Write("SFNT"u8); w.Write((ushort)0x08); w.Write((ushort)0);
        w.Write(names.ToArray());
        foreach (var f in files)
            w.Write(f.Data);
        return output.ToArray();
    }

    [Fact]
    public void ReadsNamedEntries()
    {
        var sarc = SarcArchive.Read(BuildSarc(("a.bin", [1, 2, 3]), ("dir/b.txt", "hello"u8.ToArray())));
        Assert.Equal(2, sarc.Entries.Count);
        Assert.Equal(new byte[] { 1, 2, 3 }, sarc.Find("a.bin")!.Data.ToArray());
        Assert.Equal("hello", Encoding.UTF8.GetString(sarc.Find("dir/b.txt")!.Data.Span));
        Assert.Null(sarc.Find("missing"));
    }

    [Fact]
    public void RejectsNonSarc() => Assert.Throws<InvalidDataException>(() => SarcArchive.Read([1, 2, 3, 4]));
}

public class BymlTests
{
    /// <summary>
    /// Hand-assembled BYML v3 (LE): { "Flag": "o", "List": [true, 1.5f], "Num": 7 }.
    /// </summary>
    private static byte[] BuildSample()
    {
        var b = new BinaryWriter(new MemoryStream());
        void At(int offset) { while (b.BaseStream.Length < offset) b.Write((byte)0); b.BaseStream.Position = offset; }

        // Header
        b.Write("YB"u8); b.Write((ushort)3); b.Write(0x10); b.Write(0x30); b.Write(0x50);

        // Key table @0x10: "Flag", "List", "Num"
        At(0x10);
        b.Write(0xC2 | 3 << 8); b.Write(16); b.Write(21); b.Write(26);
        b.Write("Flag\0List\0Num\0"u8);

        // String table @0x30: "o"
        At(0x30);
        b.Write(0xC2 | 1 << 8); b.Write(8);
        b.Write("o\0"u8);

        // Root hash @0x50
        At(0x50);
        b.Write(0xC1 | 3 << 8);
        b.Write(0 | 0xA0 << 24); b.Write(0);     // Flag -> string 0
        b.Write(1 | 0xC0 << 24); b.Write(0x80);  // List -> array @0x80
        b.Write(2 | 0xD1 << 24); b.Write(7);     // Num  -> int 7

        // Array @0x80: [bool true, float 1.5]
        At(0x80);
        b.Write(0xC0 | 2 << 8);
        b.Write(new byte[] { 0xD0, 0xD2, 0, 0 });
        b.Write(1); b.Write(1.5f);

        return ((MemoryStream)b.BaseStream).ToArray();
    }

    [Fact]
    public void ParsesHashArrayAndScalars()
    {
        var root = Assert.IsType<Dictionary<string, object?>>(BymlReader.Parse(BuildSample()));
        Assert.Equal("o", root.GetString("Flag"));
        Assert.Equal(7, root.GetInt("Num"));
        var list = root.GetList("List");
        Assert.Equal(true, list[0]);
        Assert.Equal(1.5f, list[1]);
    }

    [Fact]
    public void RejectsNonByml() => Assert.Throws<InvalidDataException>(() => BymlReader.Parse([0, 0, 0, 0, 0, 0, 0, 0]));
}

public class TegraSwizzleTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(16, 0, 32)]
    [InlineData(0, 1, 16)]
    [InlineData(32, 0, 256)]
    [InlineData(0, 2, 64)]
    [InlineData(1, 0, 1)]
    public void GobOffsetsMatchTegraLayout(int xBytes, int y, int expected) =>
        Assert.Equal(expected, TegraSwizzle.GetBlockLinearOffset(xBytes, y, widthInGobs: 1, blockHeight: 1));

    [Fact]
    public void NextGobFollowsBlockHeight()
    {
        // With 4 GOBs per block, the GOB to the right starts after the whole 4-GOB column.
        Assert.Equal(512 * 4, TegraSwizzle.GetBlockLinearOffset(64, 0, widthInGobs: 2, blockHeight: 4));
        Assert.Equal(512, TegraSwizzle.GetBlockLinearOffset(0, 8, widthInGobs: 2, blockHeight: 4));
    }

    [Theory]
    [InlineData(32, 32, 8, 2)]
    [InlineData(7, 13, 16, 1)]
    [InlineData(128, 64, 4, 4)]
    [InlineData(3, 1, 1, 0)]
    public void SwizzleRoundTrips(int w, int h, int bpe, int blockHeightLog2)
    {
        var linear = new byte[w * h * bpe];
        new Random(w * 31 + h).NextBytes(linear);
        var swizzled = TegraSwizzle.Swizzle(linear, w, h, bpe, blockHeightLog2);
        Assert.Equal(TegraSwizzle.GetBlockLinearSize(w, h, bpe, 1 << blockHeightLog2), swizzled.Length);
        Assert.Equal(linear, TegraSwizzle.Deswizzle(swizzled, w, h, bpe, blockHeightLog2));
    }

    [Theory]
    [InlineData(2, 32, 2)]
    [InlineData(2, 16, 1)]
    [InlineData(2, 8, 0)]
    [InlineData(4, 128, 4)]
    [InlineData(4, 48, 3)]
    public void MipBlockHeightShrinksWithMipHeight(int mip0Log2, int heightInElements, int expected) =>
        Assert.Equal(expected, TegraSwizzle.GetMipBlockHeightLog2(mip0Log2, heightInElements));
}
