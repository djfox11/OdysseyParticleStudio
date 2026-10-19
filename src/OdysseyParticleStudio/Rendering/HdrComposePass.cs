using System.Numerics;
using OdysseyParticleStudio.Smo.Graphics;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>Turns the HDR scene into the displayed image (drawing into the bound framebuffer); false to use the default.</summary>
public interface ISceneCompose
{
    bool Compose(int hdrTexture, int width, int height);
}

/// <summary>
/// The game's final HDR → display pass (alHdrCompose, compiled from the romfs source) with a preset's HdrCompose
/// settings: exposure and the tone curve (exposure, power, or Insomniac's S-curve with the coefficients al::HdrCompose
/// computes), plus the cartoon step when the preset uses it. The result is display-ready (no further gamma).
/// </summary>
public sealed class HdrComposePass : ISceneCompose, IDisposable
{
    private readonly AglShaderLibrary _shaders;
    private readonly int _quadVao, _quadVbo, _exposure;
    private AglUniformBlock? _info;
    private int _lut;
    private ColorCorrection? _lutSource;

    public HdrComposePass(AglShaderLibrary shaders)
    {
        _shaders = shaders;
        float[] vertices = [-0.5f, -0.5f, 0, 0, 1, 0.5f, -0.5f, 0, 1, 1, -0.5f, 0.5f, 0, 0, 0, 0.5f, 0.5f, 0, 1, 0];
        _quadVao = GL.GenVertexArray();
        _quadVbo = GL.GenBuffer();
        GL.BindVertexArray(_quadVao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _quadVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.StaticDraw);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 5 * sizeof(float), 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, 5 * sizeof(float), 3 * sizeof(float));
        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);

        // Auto exposure: SMO's presets clamp its range to [1, 1], so the exposure texture's alpha is 1.
        _exposure = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _exposure);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba16f, 1, 1, 0, PixelFormat.Rgba, PixelType.Float, new float[] { 1, 1, 1, 1 });
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.BindTexture(TextureTarget.Texture2D, 0);
    }

    /// <summary>The preset whose HdrCompose settings apply; null leaves the default tonemap.</summary>
    public GraphicsPreset? Preset { get; set; }

    /// <summary>The preset's colour correction, applied as the game's 8×8×8 LUT after tone mapping (null or identity: none).</summary>
    public ColorCorrection? ColorCorrection { get; set; }

    /// <summary>Multiplies the preset's exposure (1 = as the game).</summary>
    public float ExposureScale { get; set; } = 1;

    public string? Error { get; private set; }

    public bool Compose(int hdrTexture, int width, int height)
    {
        if (Preset is not { } preset)
            return false;
        var hdr = preset.Hdr;
        var archive = _shaders.Archive("alHdrCompose");
        var toneMaps = archive?.FindProgram("alHdrCompose")?.Macros.FirstOrDefault(m => m.Name == "TONE_MAP_TYPE")?.Values ?? [];
        string toneMap = toneMaps.Contains(hdr.ToneMapType.ToString()) ? hdr.ToneMapType.ToString() : "8";
        bool correct = ColorCorrection is { IsIdentity: false };
        var program = _shaders.Get("alHdrCompose", "alHdrCompose", new Dictionary<string, string>
        {
            ["RENDER_TYPE"] = "0",
            ["USING_CARTOON"] = hdr.ToonShadeRate > 0 ? "1" : "0",
            ["EFFECT_TYPE"] = "0",
            ["TONE_MAP_TYPE"] = toneMap,
            ["COLOR_CORRECTION_TYPE"] = correct ? "1" : "0",
            ["INDIRECT_TYPE"] = "0",
            ["CAMERA_MASK_TYPE"] = "0",
            ["CHROMATIC_ABERRATION"] = "0",
            ["REDUCED_BUFFER_TYPE"] = "0",
            ["IS_USE_ADJUST_REDUCE_BUFFER"] = "0",
            ["IS_OUTPUT_LUMA"] = "0",
            ["IS_COMPOSE_CAMERA_BLUR"] = "0",
        });
        if (program?.Block("HdrComposeInfo") is not { } layout)
        {
            Error = program == null ? _shaders.Failures.LastOrDefault().Value : "alHdrCompose has no HdrComposeInfo block";
            return false;
        }
        Error = null;

        _info ??= new AglUniformBlock(layout);
        _info.Set("uExposure", MathF.Max(hdr.Exposure, 0.001f) * ExposureScale);
        _info.Set("uToneMapPowBase", hdr.ToneMapPowerBase);
        _info.Set("uToonShadeRate", hdr.ToonShadeRate);
        _info.Set("uToonStep", hdr.ToonStep);
        _info.Set("uToonWidth", hdr.ToonWidth);
        _info.Set("uShoulderStrength", hdr.ShoulderStrength);
        _info.Set("uLinearStrength", hdr.LinearStrength);
        _info.Set("uLinearAngle", hdr.LinearAngle);
        _info.Set("uToeStrength", hdr.ToeStrength);
        _info.Set("uToeNumerator", hdr.ToeNumerator);
        _info.Set("uToeDenominator", hdr.ToeDenominator);
        _info.Set("uCrossOver", hdr.CrossOver);
        var (toe, shoulder) = hdr.SCurveCoefficients();
        _info.Set("uToeCoeff", toe);
        _info.Set("uSholuderCoeff", shoulder);
        _info.Set("uLumaCoeff", new Vector4(0.298912f, 0.586611f, 0.114477f, 0));
        // The LUT's grid points sit at texel centres: [0, 1] maps to [0.5, 7.5] / 8.
        const float n = ColorCorrection.LutSize;
        _info.Set("uColorCorrectionCoeff", new Vector2((n - 1) / n, 0.5f / n));
        if (correct)
            UpdateLut(ColorCorrection!);

        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.StencilTest);
        GL.Viewport(0, 0, width, height);
        program.Use();
        program.Bind("HdrComposeInfo", _info);
        program.BindTexture("uHdrImage", TextureTarget.Texture2D, hdrTexture);
        program.BindTexture("uExposureTexture", TextureTarget.Texture2D, _exposure);
        if (correct)
            program.BindTexture("uColorCorrectionTable", TextureTarget.Texture3D, _lut);
        GL.BindVertexArray(_quadVao);
        GL.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
        GL.BindVertexArray(0);
        GL.UseProgram(0);
        GL.ActiveTexture(TextureUnit.Texture0);
        return true;
    }

    private void UpdateLut(ColorCorrection correction)
    {
        if (ReferenceEquals(correction, _lutSource) && _lut != 0)
            return;
        _lutSource = correction;
        if (_lut == 0)
            _lut = GL.GenTexture();
        const int n = ColorCorrection.LutSize;
        GL.BindTexture(TextureTarget.Texture3D, _lut);
        GL.TexImage3D(TextureTarget.Texture3D, 0, PixelInternalFormat.Rgba8, n, n, n, 0, PixelFormat.Rgba, PixelType.UnsignedByte, correction.BakeLut());
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapR, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture3D, 0);
    }

    public void Dispose()
    {
        if (_lut != 0) GL.DeleteTexture(_lut);
        GL.DeleteVertexArray(_quadVao);
        GL.DeleteBuffer(_quadVbo);
        GL.DeleteTexture(_exposure);
        _info?.Dispose();
    }
}
