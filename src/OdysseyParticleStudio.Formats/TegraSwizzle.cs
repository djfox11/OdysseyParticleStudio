namespace OdysseyParticleStudio.Formats;

/// <summary>
/// Tegra X1 "block linear" surface layout. A surface is tiled into GOBs (64 bytes x 8 rows = 512 bytes),
/// stacked vertically into blocks of 2^blockHeightLog2 GOBs. Addresses are in bytes of "elements"
/// (one element = one pixel, or one 4x4 block for compressed formats).
/// </summary>
public static class TegraSwizzle
{
    private const int GobWidthBytes = 64;
    private const int GobHeight = 8;
    private const int GobSize = GobWidthBytes * GobHeight;

    /// <summary>Byte offset of element (x bytes, y rows) inside a block-linear surface.</summary>
    public static int GetBlockLinearOffset(int xBytes, int y, int widthInGobs, int blockHeight)
    {
        int blockRowBytes = GobSize * blockHeight * widthInGobs;
        int offset = y / (GobHeight * blockHeight) * blockRowBytes
                   + xBytes / GobWidthBytes * GobSize * blockHeight
                   + y % (GobHeight * blockHeight) / GobHeight * GobSize;

        // Position inside the 512-byte GOB.
        offset += xBytes % 64 / 32 * 256
                + y % 8 / 2 * 64
                + xBytes % 32 / 16 * 32
                + y % 2 * 16
                + xBytes % 16;
        return offset;
    }

    /// <summary>Size in bytes a block-linear surface occupies (padded to whole GOBs and blocks).</summary>
    public static int GetBlockLinearSize(int widthInElements, int heightInElements, int bytesPerElement, int blockHeight)
    {
        int widthInGobs = DivRoundUp(widthInElements * bytesPerElement, GobWidthBytes);
        int heightInBlocks = DivRoundUp(heightInElements, GobHeight * blockHeight);
        return widthInGobs * heightInBlocks * GobSize * blockHeight;
    }

    public static byte[] Deswizzle(ReadOnlySpan<byte> source, int widthInElements, int heightInElements, int bytesPerElement, int blockHeightLog2) =>
        Convert(source, widthInElements, heightInElements, bytesPerElement, blockHeightLog2, toLinear: true);

    public static byte[] Swizzle(ReadOnlySpan<byte> linear, int widthInElements, int heightInElements, int bytesPerElement, int blockHeightLog2) =>
        Convert(linear, widthInElements, heightInElements, bytesPerElement, blockHeightLog2, toLinear: false);

    private static byte[] Convert(ReadOnlySpan<byte> source, int width, int height, int bpe, int blockHeightLog2, bool toLinear)
    {
        int blockHeight = 1 << blockHeightLog2;
        int widthInGobs = DivRoundUp(width * bpe, GobWidthBytes);
        int pitch = width * bpe;
        var dest = new byte[toLinear ? pitch * height : GetBlockLinearSize(width, height, bpe, blockHeight)];

        // bpe is always a power of two in practice (1..16), so elements never straddle a 16-byte GOB sector.
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int swizzled = GetBlockLinearOffset(x * bpe, y, widthInGobs, blockHeight);
                int linear = y * pitch + x * bpe;
                if (toLinear)
                {
                    if (swizzled + bpe <= source.Length)
                        source.Slice(swizzled, bpe).CopyTo(dest.AsSpan(linear));
                }
                else
                {
                    source.Slice(linear, bpe).CopyTo(dest.AsSpan(swizzled));
                }
            }
        }
        return dest;
    }

    /// <summary>
    /// Block height used for a mip level: the mip-0 block height is shrunk while the mip is
    /// at most half as tall as a block (matches nn::gfx / Switch Toolbox behaviour).
    /// </summary>
    public static int GetMipBlockHeightLog2(int mip0BlockHeightLog2, int mipHeightInElements)
    {
        int log2 = mip0BlockHeightLog2;
        while (log2 > 0 && mipHeightInElements <= (1 << (log2 - 1)) * GobHeight)
            log2--;
        return log2;
    }

    public static int DivRoundUp(int value, int divisor) => (value + divisor - 1) / divisor;
}
