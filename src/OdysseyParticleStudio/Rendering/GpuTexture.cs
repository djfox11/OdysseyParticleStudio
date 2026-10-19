using OdysseyParticleStudio.Vfx.Textures;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>A 2D GL texture created from a <see cref="DecodedTexture"/> (block-compressed data is uploaded as-is).</summary>
public sealed class GpuTexture : IDisposable
{
    // Raw GL enum values: OpenTK 3's enum member names for these extensions vary between builds.
    private const int RgbaDxt1 = 0x83F1, RgbaDxt3 = 0x83F2, RgbaDxt5 = 0x83F3;
    private const int SrgbAlphaDxt1 = 0x8C4D, SrgbAlphaDxt3 = 0x8C4E, SrgbAlphaDxt5 = 0x8C4F;
    private const int RedRgtc1 = 0x8DBB, SignedRedRgtc1 = 0x8DBC, RgRgtc2 = 0x8DBD, SignedRgRgtc2 = 0x8DBE;
    private const int RgbaBptc = 0x8E8C, SrgbAlphaBptc = 0x8E8D, RgbBptcSigned = 0x8E8E, RgbBptcUnsigned = 0x8E8F;
    private const int SwizzleR = 0x8E42, SwizzleG = 0x8E43, SwizzleB = 0x8E44, SwizzleA = 0x8E45;
    private const int Rgb565 = 0x8D62;

    private readonly TextureChannel[] _baseMapping;
    private TextureChannel[] _currentMapping;

    public int Handle { get; }
    public int Width { get; }
    public int Height { get; }
    public int FirstMip { get; }
    public int LevelCount { get; }
    public TextureFormatInfo Format { get; }
    public IntPtr ImGuiId => (IntPtr)Handle;

    private GpuTexture(int handle, DecodedTexture source, int levelCount)
    {
        Handle = handle;
        Width = TextureDecoder.MipSize(source.Width, source.FirstMip);
        Height = TextureDecoder.MipSize(source.Height, source.FirstMip);
        FirstMip = source.FirstMip;
        LevelCount = levelCount;
        Format = source.Format;
        _baseMapping = source.ChannelMapping;
        _currentMapping = _baseMapping;
    }

    /// <summary>Uploads layer 0 of a decoded texture. Must be called on the GL thread.</summary>
    public static GpuTexture Upload(DecodedTexture texture)
    {
        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, handle);
        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 1);

        var format = texture.Format;
        var surfaces = texture.Surfaces.Where(s => s.Layer == 0).OrderBy(s => s.Mip).ToList();
        for (int i = 0; i < surfaces.Count; i++)
        {
            var s = surfaces[i];
            if (format.IsCompressed)
                GL.CompressedTexImage2D(TextureTarget.Texture2D, i, (InternalFormat)CompressedFormat(format), s.Width, s.Height, 0, s.Data.Length, s.Data);
            else
            {
                var (internalFormat, pixelFormat, pixelType) = UncompressedFormat(format);
                GL.TexImage2D(TextureTarget.Texture2D, i, internalFormat, s.Width, s.Height, 0, pixelFormat, pixelType, s.Data);
            }
        }

        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureBaseLevel, 0);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxLevel, surfaces.Count - 1);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

        var result = new GpuTexture(handle, texture, surfaces.Count);
        result.ApplySwizzle(texture.ChannelMapping);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        return result;
    }

    /// <summary>
    /// Shows the texture through its BNTX component mapping, optionally isolating channels
    /// (mask = which of R,G,B,A to show; a single channel is shown as greyscale).
    /// </summary>
    public void SetView(bool r, bool g, bool b, bool a, int mipLevel, bool nearest)
    {
        var m = _baseMapping;
        int shown = (r ? 1 : 0) + (g ? 1 : 0) + (b ? 1 : 0);
        TextureChannel[] mapping;
        if (shown == 1 && !a)
        {
            var only = r ? m[0] : g ? m[1] : m[2];
            mapping = [only, only, only, TextureChannel.One];
        }
        else if (shown == 0 && a)
            mapping = [m[3], m[3], m[3], TextureChannel.One];
        else
            mapping = [r ? m[0] : TextureChannel.Zero, g ? m[1] : TextureChannel.Zero, b ? m[2] : TextureChannel.Zero, a ? m[3] : TextureChannel.One];

        GL.BindTexture(TextureTarget.Texture2D, Handle);
        if (!mapping.SequenceEqual(_currentMapping))
            ApplySwizzle(mapping);
        int level = Math.Clamp(mipLevel, 0, LevelCount - 1);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureBaseLevel, level);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)(nearest ? TextureMinFilter.NearestMipmapNearest : TextureMinFilter.LinearMipmapLinear));
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)(nearest ? TextureMagFilter.Nearest : TextureMagFilter.Linear));
        GL.BindTexture(TextureTarget.Texture2D, 0);
    }

    private void ApplySwizzle(TextureChannel[] mapping)
    {
        GL.TexParameter(TextureTarget.Texture2D, (TextureParameterName)SwizzleR, GLChannel(mapping[0]));
        GL.TexParameter(TextureTarget.Texture2D, (TextureParameterName)SwizzleG, GLChannel(mapping[1]));
        GL.TexParameter(TextureTarget.Texture2D, (TextureParameterName)SwizzleB, GLChannel(mapping[2]));
        GL.TexParameter(TextureTarget.Texture2D, (TextureParameterName)SwizzleA, GLChannel(mapping[3]));
        _currentMapping = mapping;
    }

    private static int GLChannel(TextureChannel c) => c switch
    {
        TextureChannel.Zero => 0,
        TextureChannel.One => 1,
        TextureChannel.Red => (int)All.Red,
        TextureChannel.Green => (int)All.Green,
        TextureChannel.Blue => (int)All.Blue,
        _ => (int)All.Alpha,
    };

    private static int CompressedFormat(TextureFormatInfo f) => f.Kind switch
    {
        TexelKind.BC1 => f.IsSrgb ? SrgbAlphaDxt1 : RgbaDxt1,
        TexelKind.BC2 => f.IsSrgb ? SrgbAlphaDxt3 : RgbaDxt3,
        TexelKind.BC3 => f.IsSrgb ? SrgbAlphaDxt5 : RgbaDxt5,
        TexelKind.BC4 => f.IsSigned ? SignedRedRgtc1 : RedRgtc1,
        TexelKind.BC5 => f.IsSigned ? SignedRgRgtc2 : RgRgtc2,
        TexelKind.BC6H => f.IsSigned ? RgbBptcSigned : RgbBptcUnsigned,
        TexelKind.BC7 => f.IsSrgb ? SrgbAlphaBptc : RgbaBptc,
        _ => throw new NotSupportedException($"No GL format for {f.Name}."),
    };

    private static (PixelInternalFormat, PixelFormat, PixelType) UncompressedFormat(TextureFormatInfo f) => f.Kind switch
    {
        TexelKind.R8 => (f.IsSigned ? PixelInternalFormat.R8Snorm : PixelInternalFormat.R8, PixelFormat.Red, f.IsSigned ? PixelType.Byte : PixelType.UnsignedByte),
        TexelKind.RG8 => (f.IsSigned ? PixelInternalFormat.Rg8Snorm : PixelInternalFormat.Rg8, PixelFormat.Rg, f.IsSigned ? PixelType.Byte : PixelType.UnsignedByte),
        TexelKind.RGBA8 => (f.IsSrgb ? PixelInternalFormat.Srgb8Alpha8 : PixelInternalFormat.Rgba8, PixelFormat.Rgba, PixelType.UnsignedByte),
        TexelKind.BGRA8 => (f.IsSrgb ? PixelInternalFormat.Srgb8Alpha8 : PixelInternalFormat.Rgba8, PixelFormat.Bgra, PixelType.UnsignedByte),
        TexelKind.R5G6B5 => ((PixelInternalFormat)Rgb565, PixelFormat.Rgb, PixelType.UnsignedShort565Reversed),
        TexelKind.RGBA4 => (PixelInternalFormat.Rgba4, PixelFormat.Rgba, PixelType.UnsignedShort4444Reversed),
        TexelKind.RGB5A1 => (PixelInternalFormat.Rgb5A1, PixelFormat.Rgba, PixelType.UnsignedShort1555Reversed),
        TexelKind.RGB10A2 => (PixelInternalFormat.Rgb10A2, PixelFormat.Rgba, PixelType.UnsignedInt2101010Reversed),
        TexelKind.R11G11B10F => (PixelInternalFormat.R11fG11fB10f, PixelFormat.Rgb, PixelType.UnsignedInt10F11F11FRev),
        TexelKind.R16F => (PixelInternalFormat.R16f, PixelFormat.Red, PixelType.HalfFloat),
        TexelKind.RG16F => (PixelInternalFormat.Rg16f, PixelFormat.Rg, PixelType.HalfFloat),
        TexelKind.RGBA16F => (PixelInternalFormat.Rgba16f, PixelFormat.Rgba, PixelType.HalfFloat),
        TexelKind.R32F => (PixelInternalFormat.R32f, PixelFormat.Red, PixelType.Float),
        _ => throw new NotSupportedException($"No GL format for {f.Name}."),
    };

    public void Dispose() => GL.DeleteTexture(Handle);
}
