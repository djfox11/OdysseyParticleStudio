using System.Buffers.Binary;

namespace OdysseyParticleStudio.Formats;

/// <summary>Yaz0 (SZS) LZ77-style decompression.</summary>
public static class Yaz0
{
    public const int HeaderSize = 0x10;

    public static bool IsCompressed(ReadOnlySpan<byte> data) =>
        data.Length >= HeaderSize && data[0] == 'Y' && data[1] == 'a' && data[2] == 'z' && data[3] == '0';

    public static int GetDecompressedSize(ReadOnlySpan<byte> data)
    {
        if (!IsCompressed(data))
            throw new InvalidDataException("Not a Yaz0 stream.");
        return checked((int)BinaryPrimitives.ReadUInt32BigEndian(data[4..]));
    }

    public static byte[] Decompress(ReadOnlySpan<byte> data)
    {
        var output = new byte[GetDecompressedSize(data)];
        int src = HeaderSize, dst = 0;

        while (dst < output.Length)
        {
            byte code = data[src++];
            for (int bit = 0; bit < 8 && dst < output.Length; bit++, code <<= 1)
            {
                if ((code & 0x80) != 0)
                {
                    output[dst++] = data[src++];
                    continue;
                }

                byte b1 = data[src++], b2 = data[src++];
                int distance = ((b1 & 0x0F) << 8 | b2) + 1;
                int length = b1 >> 4;
                length = length == 0 ? data[src++] + 0x12 : length + 2;

                int copyFrom = dst - distance;
                if (copyFrom < 0)
                    throw new InvalidDataException($"Yaz0 back-reference before start of output at 0x{dst:X}.");

                // Byte-by-byte on purpose: the source and destination ranges may overlap (run-length style).
                for (int i = 0; i < length; i++)
                    output[dst++] = output[copyFrom + i];
            }
        }
        return output;
    }

    /// <summary>Returns the data decompressed if it is Yaz0, otherwise the input unchanged.</summary>
    public static byte[] DecompressIfNeeded(byte[] data) => IsCompressed(data) ? Decompress(data) : data;
}
