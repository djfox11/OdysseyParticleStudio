using OdysseyParticleStudio.Formats;

namespace OdysseyParticleStudio.Vfx.Textures;

/// <summary>One deswizzled mip level of one array layer, in linear element order (still block-compressed if the format is).</summary>
public sealed record DecodedSurface(int Layer, int Mip, int Width, int Height, byte[] Data);

/// <summary>A texture converted from Tegra block-linear layout to linear layout, ready for GPU upload.</summary>
public sealed class DecodedTexture
{
    public required string Name { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int MipCount { get; init; }
    public required int LayerCount { get; init; }
    public required TextureFormatInfo Format { get; init; }
    public required TextureChannel[] ChannelMapping { get; init; }

    /// <summary>Surfaces ordered by layer, then mip.</summary>
    public required IReadOnlyList<DecodedSurface> Surfaces { get; init; }

    /// <summary>Index of the first mip loaded (non-zero when only small mips were decoded, e.g. for thumbnails).</summary>
    public int FirstMip { get; init; }

    public DecodedSurface GetSurface(int layer, int mip) =>
        Surfaces.First(s => s.Layer == layer && s.Mip == mip);
}

public static class TextureDecoder
{
    /// <summary>
    /// Deswizzles a texture. <paramref name="maxDimension"/> skips mips larger than the given size
    /// (useful for thumbnails); the smallest mip is always kept.
    /// </summary>
    public static DecodedTexture Decode(TextureEntry entry, int maxDimension = int.MaxValue)
    {
        var tex = entry.Texture;
        var format = entry.Format;
        if (!format.IsSupported)
            throw new NotSupportedException($"Texture format {format.Name} is not supported yet.");

        int mipCount = entry.MipCount;
        int firstMip = 0;
        while (firstMip < mipCount - 1 && Math.Max(MipSize(entry.Width, firstMip), MipSize(entry.Height, firstMip)) > maxDimension)
            firstMip++;

        bool blockLinear = tex.TileMode.ToString() != "LinearAligned";
        var surfaces = new List<DecodedSurface>();
        for (int layer = 0; layer < entry.LayerCount; layer++)
        {
            for (int mip = firstMip; mip < mipCount; mip++)
            {
                int w = MipSize(entry.Width, mip), h = MipSize(entry.Height, mip);
                int we = format.WidthInElements(w), he = format.HeightInElements(h);
                byte[] source = tex.TextureData[layer][mip];

                byte[] linear;
                if (blockLinear)
                {
                    int blockHeightLog2 = mip == 0
                        ? (int)tex.BlockHeightLog2
                        : TegraSwizzle.GetMipBlockHeightLog2((int)tex.BlockHeightLog2, he);
                    linear = TegraSwizzle.Deswizzle(source, we, he, format.BytesPerElement, blockHeightLog2);
                }
                else
                {
                    linear = source.AsSpan(0, Math.Min(source.Length, we * he * format.BytesPerElement)).ToArray();
                }
                surfaces.Add(new DecodedSurface(layer, mip, w, h, linear));
            }
        }

        return new DecodedTexture
        {
            Name = entry.Name,
            Width = entry.Width,
            Height = entry.Height,
            MipCount = mipCount,
            LayerCount = entry.LayerCount,
            Format = format,
            ChannelMapping = entry.ChannelMapping,
            Surfaces = surfaces,
            FirstMip = firstMip,
        };
    }

    public static int MipSize(int size, int mip) => Math.Max(1, size >> mip);
}
