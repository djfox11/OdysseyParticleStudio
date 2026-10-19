namespace OdysseyParticleStudio.Vfx.Textures;

/// <summary>Families of texel encodings the viewer knows how to upload.</summary>
public enum TexelKind
{
    Unsupported,
    R8,
    RG8,
    RGBA8,
    BGRA8,
    R5G6B5,
    RGBA4,
    RGB5A1,
    RGB10A2,
    R11G11B10F,
    R16F,
    RG16F,
    RGBA16F,
    R32F,
    BC1,
    BC2,
    BC3,
    BC4,
    BC5,
    BC6H,
    BC7,
    Astc,
}

/// <summary>Layout of one BNTX surface format (element = pixel, or one compressed block).</summary>
public sealed record TextureFormatInfo(
    string Name,
    TexelKind Kind,
    int BlockWidth,
    int BlockHeight,
    int BytesPerElement,
    bool IsSrgb,
    bool IsSigned,
    bool IsFloat)
{
    public bool IsCompressed => BlockWidth > 1 || BlockHeight > 1;
    public bool IsSupported => Kind != TexelKind.Unsupported && Kind != TexelKind.Astc;

    public int WidthInElements(int width) => (width + BlockWidth - 1) / BlockWidth;
    public int HeightInElements(int height) => (height + BlockHeight - 1) / BlockHeight;

    /// <summary>Maps a BNTX surface format name such as "BC1_SRGB" or "R8_G8_B8_A8_UNORM".</summary>
    public static TextureFormatInfo FromBntxName(string name)
    {
        string upper = name.ToUpperInvariant();
        bool srgb = upper.EndsWith("_SRGB");
        bool snorm = upper.EndsWith("_SNORM") || upper.EndsWith("_SINT");
        bool isFloat = upper.EndsWith("_FLOAT") || upper.EndsWith("_UFLOAT") || upper.EndsWith("_SF16") || upper.EndsWith("_UF16");
        string body = upper[..Math.Max(0, upper.LastIndexOf('_'))];

        TextureFormatInfo Make(TexelKind kind, int bw, int bh, int bpe) => new(name, kind, bw, bh, bpe, srgb, snorm, isFloat);

        if (body.StartsWith("ASTC_"))
        {
            // e.g. ASTC_4x4_UNORM
            var dims = body[5..].Split('X');
            return Make(TexelKind.Astc, int.Parse(dims[0]), int.Parse(dims[1]), 16);
        }

        return body switch
        {
            "BC1" => Make(TexelKind.BC1, 4, 4, 8),
            "BC2" => Make(TexelKind.BC2, 4, 4, 16),
            "BC3" => Make(TexelKind.BC3, 4, 4, 16),
            "BC4" => Make(TexelKind.BC4, 4, 4, 8),
            "BC5" => Make(TexelKind.BC5, 4, 4, 16),
            "BC6" or "BC6H" => Make(TexelKind.BC6H, 4, 4, 16),
            "BC7" => Make(TexelKind.BC7, 4, 4, 16),
            "R8" => Make(TexelKind.R8, 1, 1, 1),
            "R8_G8" => Make(TexelKind.RG8, 1, 1, 2),
            "R8_G8_B8_A8" => Make(TexelKind.RGBA8, 1, 1, 4),
            "B8_G8_R8_A8" => Make(TexelKind.BGRA8, 1, 1, 4),
            "R5_G6_B5" => Make(TexelKind.R5G6B5, 1, 1, 2),
            "R4_G4_B4_A4" => Make(TexelKind.RGBA4, 1, 1, 2),
            "R5_G5_B5_A1" => Make(TexelKind.RGB5A1, 1, 1, 2),
            "R10_G10_B10_A2" => Make(TexelKind.RGB10A2, 1, 1, 4),
            "R11_G11_B10" => Make(TexelKind.R11G11B10F, 1, 1, 4),
            "R16" when isFloat => Make(TexelKind.R16F, 1, 1, 2),
            "R16_G16" when isFloat => Make(TexelKind.RG16F, 1, 1, 4),
            "R16_G16_B16_A16" when isFloat => Make(TexelKind.RGBA16F, 1, 1, 8),
            "R32" when isFloat => Make(TexelKind.R32F, 1, 1, 4),
            _ => Make(TexelKind.Unsupported, 1, 1, 4),
        };
    }
}

/// <summary>Source of a sampled channel (BNTX component mapping).</summary>
public enum TextureChannel
{
    Zero,
    One,
    Red,
    Green,
    Blue,
    Alpha,
}
