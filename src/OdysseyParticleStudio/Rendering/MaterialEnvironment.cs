using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// The lighting inputs SMO's material shaders sample, as Cafe Shader Studio provides them: its prefiltered HDR
/// environment cube (CubemapHDR2.dds, RGBA8 with HDR encoded in alpha; 6 mips) and its 2×1 directional-light colour
/// map (HalfMap.dds, R11G11B10F). Both ship with CSS (MIT) and are copied next to the app at build time. Shadows and
/// the light sphere get neutral textures, as in CSS. If the files are missing, a plain grey cube stands in.
/// </summary>
public sealed class MaterialEnvironment : IDisposable
{
    public int Cube { get; }
    public int DirectionalLight { get; }
    public int Black { get; }
    public int White { get; }

    /// <summary>Why the CSS textures couldn't be loaded, or null.</summary>
    public string? Error { get; }

    public MaterialEnvironment()
    {
        Black = Solid(0, 0, 0, 0);
        White = Solid(255, 255, 255, 255);
        string resources = Path.Combine(AppContext.BaseDirectory, "Resources");
        try
        {
            Cube = LoadCube(Path.Combine(resources, "CubemapHDR2.dds"));
            DirectionalLight = LoadHalfMap(Path.Combine(resources, "HalfMap.dds"));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = ex.Message;
            Cube = GreyCube();
            DirectionalLight = Solid(255, 255, 255, 255);
        }
    }

    /// <summary>An uncompressed RGBA8 cube DDS: six faces, each with its mip chain, as CSS uploads it (no flip, linear).</summary>
    private static int LoadCube(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 128 || BitConverter.ToUInt32(data, 0) != 0x20534444)
            throw new InvalidDataException($"{Path.GetFileName(path)} is not a DDS file.");
        int height = BitConverter.ToInt32(data, 12), width = BitConverter.ToInt32(data, 16);
        int mips = Math.Max(1, BitConverter.ToInt32(data, 28));
        if (BitConverter.ToInt32(data, 88) != 32 || width != height)
            throw new InvalidDataException($"{Path.GetFileName(path)}: expected a square RGBA8 cube.");

        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.TextureCubeMap, texture);
        int offset = 128;
        for (int face = 0; face < 6; face++)
        {
            for (int mip = 0; mip < mips; mip++)
            {
                int size = Math.Max(1, width >> mip);
                int bytes = size * size * 4;
                if (offset + bytes > data.Length)
                    throw new InvalidDataException($"{Path.GetFileName(path)} is truncated.");
                GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, mip, PixelInternalFormat.Rgba8, size, size, 0,
                    PixelFormat.Rgba, PixelType.UnsignedByte, ref data[offset]);
                offset += bytes;
            }
        }
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMaxLevel, mips - 1);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.Enable(EnableCap.TextureCubeMapSeamless);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        return texture;
    }

    /// <summary>A DX10 DDS holding a small R11G11B10F texture (DXGI format 26).</summary>
    private static int LoadHalfMap(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 148 || BitConverter.ToUInt32(data, 0) != 0x20534444 || BitConverter.ToUInt32(data, 84) != 0x30315844 || BitConverter.ToUInt32(data, 128) != 26)
            throw new InvalidDataException($"{Path.GetFileName(path)}: expected a DX10 R11G11B10F DDS.");
        int height = BitConverter.ToInt32(data, 12), width = BitConverter.ToInt32(data, 16);
        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, texture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.R11fG11fB10f, width, height, 0, PixelFormat.Rgb,
            PixelType.UnsignedInt10F11F11FRev, ref data[148]);
        Filter(TextureTarget.Texture2D);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        return texture;
    }

    private static int Solid(byte r, byte g, byte b, byte a)
    {
        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, texture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, new[] { r, g, b, a });
        Filter(TextureTarget.Texture2D);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        return texture;
    }

    private static int GreyCube()
    {
        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.TextureCubeMap, texture);
        var pixel = new byte[] { 128, 128, 128, 64 };
        for (int face = 0; face < 6; face++)
            GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, PixelInternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, pixel);
        Filter(TextureTarget.TextureCubeMap);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        return texture;
    }

    private static void Filter(TextureTarget target)
    {
        GL.TexParameter(target, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(target, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(target, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(target, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
    }

    public void Dispose()
    {
        GL.DeleteTexture(Cube);
        GL.DeleteTexture(DirectionalLight);
        GL.DeleteTexture(Black);
        GL.DeleteTexture(White);
    }
}
