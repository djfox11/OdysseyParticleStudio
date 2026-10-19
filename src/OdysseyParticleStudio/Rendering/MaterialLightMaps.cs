using System.Numerics;
using OdysseyParticleStudio.Smo.Graphics;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// Builds the material light cubes as al::LightMap does, with the game's own alLightMap programs: a light map (HDR cube,
/// six mips of rising GGX roughness) from a LightMapList entry's lights, then alComposeLightMap adds the stage cube (black
/// when there is none, as in the game) and HDR-encodes it into the RGBA8 cube the material shaders sample as _m0.
/// </summary>
public sealed class MaterialLightMaps : IDisposable
{
    public const int Size = 128;
    public const int Mips = 6;

    private readonly AglShaderLibrary _shaders;
    private readonly Dictionary<string, int> _composed = new(StringComparer.Ordinal);
    private readonly int _quadVao, _quadVbo, _fbo;
    private readonly int _blackCube;
    private readonly Dictionary<string, int> _spheres = new(StringComparer.Ordinal);
    private int _normalMap, _sphereNormalMap;
    private AglUniformBlock? _light, _lightMip, _rim, _normalParam, _faces, _hdr, _roughness;

    public MaterialLightMaps(AglShaderLibrary shaders)
    {
        _shaders = shaders;
        _fbo = GL.GenFramebuffer();
        (_quadVao, _quadVbo) = CreateQuad();
        _blackCube = GL.GenTexture();
        GL.BindTexture(TextureTarget.TextureCubeMap, _blackCube);
        for (int face = 0; face < 6; face++)
            GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, PixelInternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, new byte[4]);
        CubeFilter(1);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
    }

    /// <summary>Why the last light map failed, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// The composed RGBA8 cube for a light map (cached per map and base angle), or 0 if it can't be built. Sphere maps are
    /// not cubes; they return 0.
    /// </summary>
    /// <param name="stageCube">The stage cube map (HDR-encoded RGBA8) composed under the light map; 0 for none (black).</param>
    public int GetCube(LightMapParam map, Vector3 baseAngle, int stageCube = 0)
    {
        string key = $"{map.Name}|{baseAngle.X},{baseAngle.Y},{baseAngle.Z}|{stageCube}";
        if (_composed.TryGetValue(key, out int cube))
            return cube;
        using var restore = new GLStateScope();
        cube = 0;
        if (!map.IsSphere)
        {
            try
            {
                int lightMap = RenderLightMap(map, baseAngle);
                cube = lightMap != 0 ? Compose(lightMap, stageCube) : 0;
                if (Environment.GetEnvironmentVariable("OPS_LIGHTMAP_DUMP") == "1")
                    Dump(map.Name, lightMap, cube);
                GL.DeleteTexture(lightMap);
                Error = null;
            }
            catch (InvalidOperationException ex)
            {
                Error = ex.Message;
            }
        }
        _composed[key] = cube;
        return cube;
    }

    /// <summary>Sphere maps: 2D, two mips (GGX roughness 0.06 and 1), sampled raw by view-space normal.</summary>
    public const int SphereMips = 2;

    /// <summary>
    /// The HDR sphere light map for a sphere-type light map (cached), or 0. It isn't composed: materials sample it directly
    /// with the view-space normal, so it acts as a camera-relative matcap. Its lights are rotated only in photo mode
    /// (al::LightMap::setSphereMapUpdateEveryFrame), so never here.
    /// </summary>
    public int GetSphere(LightMapParam map)
    {
        if (_spheres.TryGetValue(map.Name, out int sphere))
            return sphere;
        using var restore = new GLStateScope();
        sphere = 0;
        if (map.IsSphere)
        {
            try
            {
                sphere = RenderLightMap(map, Vector3.Zero, sphere: true);
                Error = null;
            }
            catch (InvalidOperationException ex)
            {
                Error = ex.Message;
            }
        }
        return _spheres[map.Name] = sphere;
    }

    /// <summary>Diagnostic (OPS_LIGHTMAP_DUMP=1): mean colour per face of the HDR light map and of the decoded composed cube.</summary>
    private static void Dump(string name, int lightMap, int composed)
    {
        string[] faces = ["+X", "-X", "+Y", "-Y", "+Z", "-Z"];
        foreach (int mip in new[] { 0, 3, 5 })
        {
            int size = Math.Max(1, Size >> mip);
            var line = new System.Text.StringBuilder($"lightmap {name} mip {mip}:");
            for (int face = 0; face < 6; face++)
            {
                var hdr = new float[size * size * 4];
                GL.BindTexture(TextureTarget.TextureCubeMap, lightMap);
                GL.GetTexImage(TextureTarget.TextureCubeMapPositiveX + face, mip, PixelFormat.Rgba, PixelType.Float, hdr);
                var ldr = new byte[size * size * 4];
                GL.BindTexture(TextureTarget.TextureCubeMap, composed);
                GL.GetTexImage(TextureTarget.TextureCubeMapPositiveX + face, mip, PixelFormat.Rgba, PixelType.UnsignedByte, ldr);
                Vector3 a = default, b = default;
                for (int i = 0; i < size * size; i++)
                {
                    a += new Vector3(hdr[i * 4], hdr[i * 4 + 1], hdr[i * 4 + 2]);
                    float scale = MathF.Pow(ldr[i * 4 + 3] / 255f, 4) * 1024;
                    b += new Vector3(ldr[i * 4], ldr[i * 4 + 1], ldr[i * 4 + 2]) / 255f * scale;
                }
                a /= size * size;
                b /= size * size;
                line.Append($"  {faces[face]} hdr({a.X:0.00},{a.Y:0.00},{a.Z:0.00}) cube({b.X:0.00},{b.Y:0.00},{b.Z:0.00})");
            }
            Console.WriteLine(line);
        }
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
    }

    /// <summary>
    /// The light directions al::LightMap::calcGpu uploads: longitude/latitude (light angle + the map's base angle, degrees)
    /// to a direction, then rotated about X, Y and Z by the area's base angle (degrees).
    /// </summary>
    public static Vector3 LightDirection(LightMapLight light, LightMapParam map, Vector3 areaBaseAngle)
    {
        var angle = (light.Angle + map.BaseAngle) * (MathF.PI / 180);
        var dir = GameLighting.Rotate(GraphicsValues.DirectionFromLongitudeLatitude(angle.X, angle.Y), areaBaseAngle);
        return dir.LengthSquared() > 0 ? Vector3.Normalize(dir) : dir;
    }

    /// <summary>
    /// GGX roughness of light-map mip <paramref name="mip"/> (al::LightMap::calcGpu): t = m/5 for cubes, m for sphere maps
    /// (so their second mip is fully rough).
    /// </summary>
    public static float LightMapRoughness(int mip, bool sphere = false)
    {
        float t = Math.Clamp(sphere ? mip : mip / 5f, 0, 1);
        return MathF.Min(t * t, 1) * 0.94f + 0.06f;
    }

    private int RenderLightMap(LightMapParam map, Vector3 baseAngle, bool sphere = false)
    {
        int count = Math.Min(map.Lights.Count, 32);
        int mips = sphere ? SphereMips : Mips;
        var texture = GL.GenTexture();
        if (sphere)
        {
            GL.BindTexture(TextureTarget.Texture2D, texture);
            GL.TexStorage2D(TextureTarget2d.Texture2D, mips, SizedInternalFormat.Rgba16f, Size, Size);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxLevel, mips - 1);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.BindTexture(TextureTarget.Texture2D, 0);
        }
        else
        {
            GL.BindTexture(TextureTarget.TextureCubeMap, texture);
            GL.TexStorage2D(TextureTarget2d.TextureCubeMap, mips, SizedInternalFormat.Rgba16f, Size, Size);
            CubeFilter(mips);
            GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        }
        if (count == 0 && !sphere)
        {
            ClearCube(texture);
            return texture;
        }

        var program = _shaders.Get("alLightMap", "alLightMap", new Dictionary<string, string>
        {
            ["LM_TEXTURE_TYPE"] = sphere ? "1" : "0",
            ["LM_LIGHT_NUM"] = Math.Max(count, 1).ToString(),
            ["LM_RING_ENABLE"] = map.IsRing ? "1" : "0",
        }) ?? throw new InvalidOperationException(_shaders.Failures.LastOrDefault().Value ?? "alLightMap unavailable");
        ResetState();
        int normals = NormalMap(sphere);

        _light ??= new AglUniformBlock(program.Block("Light") ?? throw new InvalidOperationException("alLightMap has no Light block"));
        if (count == 0)
            _light.Set("uLightColor", Vector4.Zero, 0);
        for (int i = 0; i < count; i++)
        {
            var light = map.Lights[i];
            _light.Set("uLightColor", light.Color * light.Intensity, i);
            _light.Set("uLightDir", LightDirection(light, map, baseAngle), i);
            _light.Set("uLightScale", light.Scale * MathF.PI / 180, i);
            _light.Set("uLightDampPow", light.DampPow, i);
        }
        if (program.Block("Rim") is { } rimLayout)
        {
            _rim ??= new AglUniformBlock(rimLayout);
            _rim.Set("uRimColor", map.RimColor);
            _rim.Set("uRimPow", map.RimPow);
            _rim.Set("uRimWidth", map.RimWidth);
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        program.Use();
        program.Bind("Light", _light);
        if (_rim != null) program.Bind("Rim", _rim);
        program.BindTexture("cNormal", TextureTarget.Texture2D, normals);
        _lightMip ??= new AglUniformBlock(program.Block("LightMip") ?? throw new InvalidOperationException("alLightMap has no LightMip block"));
        for (int mip = 0; mip < mips; mip++)
        {
            _lightMip.Set("uRoughness", LightMapRoughness(mip, sphere));
            program.Bind("LightMip", _lightMip);
            if (sphere)
            {
                GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, texture, mip);
                GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
                GL.Viewport(0, 0, Math.Max(1, Size >> mip), Math.Max(1, Size >> mip));
            }
            else
                AttachFaces(texture, mip);
            GL.BindVertexArray(_quadVao);
            GL.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
        }
        Unbind();
        return texture;
    }

    /// <summary>alComposeLightMap: per mip m (roughness m/5), the stage cube (black here) plus the light map, HDR-encoded to RGBA8.</summary>
    private int Compose(int lightMap, int stageCube)
    {
        var program = _shaders.Get("alLightMap", "alComposeLightMap")
                      ?? throw new InvalidOperationException(_shaders.Failures.LastOrDefault().Value ?? "alComposeLightMap unavailable");
        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.TextureCubeMap, texture);
        GL.TexStorage2D(TextureTarget2d.TextureCubeMap, Mips, SizedInternalFormat.Rgba8, Size, Size);
        CubeFilter(Mips);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);

        _faces ??= new AglUniformBlock(program.Block("CubeFaceViewArray") ?? throw new InvalidOperationException("no CubeFaceViewArray"));
        string[] names = ["uProjViewInvPosX", "uProjViewInvNegX", "uProjViewInvPosY", "uProjViewInvNegY", "uProjViewInvPosZ", "uProjViewInvNegZ"];
        for (int face = 0; face < 6; face++)
            _faces.SetRows(names[face], FaceRays[face]);
        _hdr ??= HdrTranslate(program);
        _roughness ??= new AglUniformBlock(program.Block("Roughness") ?? throw new InvalidOperationException("no Roughness block"));

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        ResetState();
        program.Use();
        program.Bind("CubeFaceViewArray", _faces);
        program.Bind("HDRTranslate", _hdr);
        program.BindTexture("cTexLightMap", TextureTarget.TextureCubeMap, lightMap);
        program.BindTexture("cTexCubeMap", TextureTarget.TextureCubeMap, stageCube != 0 ? stageCube : _blackCube);
        for (int mip = 0; mip < Mips; mip++)
        {
            _roughness.Set("uRoughness", mip / 5f);
            program.Bind("Roughness", _roughness);
            AttachFaces(texture, mip);
            GL.BindVertexArray(_quadVao);
            GL.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
        }
        Unbind();
        return texture;
    }

    /// <summary>
    /// Per face, the matrix (rows) that turns the full-screen position (x, y, 1, 1) into the direction alLightMap stored
    /// at that texel. The faces follow agl's cube convention (sampled with (x, y, −z)), read off alLightMap's normal_0..5.
    /// </summary>
    internal static readonly Vector4[][] FaceRays =
    [
        [new(0, 0, 1, 0), new(0, -1, 0, 0), new(1, 0, 0, 0), new(0, 0, 0, 1)],    // +X: ( 1, −y,  x)
        [new(0, 0, -1, 0), new(0, -1, 0, 0), new(-1, 0, 0, 0), new(0, 0, 0, 1)],  // −X: (−1, −y, −x)
        [new(1, 0, 0, 0), new(0, 0, 1, 0), new(0, -1, 0, 0), new(0, 0, 0, 1)],    // +Y: ( x,  1, −y)
        [new(1, 0, 0, 0), new(0, 0, -1, 0), new(0, 1, 0, 0), new(0, 0, 0, 1)],    // −Y: ( x, −1,  y)
        [new(1, 0, 0, 0), new(0, -1, 0, 0), new(0, 0, -1, 0), new(0, 0, 0, 1)],   // +Z: ( x, −y, −1)
        [new(-1, 0, 0, 0), new(0, -1, 0, 0), new(0, 0, 1, 0), new(0, 0, 0, 1)],   // −Z: (−x, −y,  1)
    ];

    /// <summary>
    /// The normal map alLightMapNormal draws: for cubes, one face's normals, which alLightMap permutes per face; for sphere
    /// maps, the visible hemisphere (view space, +Z towards the viewer).
    /// </summary>
    private int NormalMap(bool sphere)
    {
        int cached = sphere ? _sphereNormalMap : _normalMap;
        if (cached != 0)
            return cached;
        var program = _shaders.Get("alLightMap", "alLightMapNormal", new Dictionary<string, string> { ["TEXTURE_TYPE"] = sphere ? "1" : "0" })
                      ?? throw new InvalidOperationException(_shaders.Failures.LastOrDefault().Value ?? "alLightMapNormal unavailable");
        _normalParam ??= new AglUniformBlock(program.Block("NormalParam") ?? throw new InvalidOperationException("no NormalParam block"));
        _normalParam.Set("uSphereSize", (float)Size);
        _normalParam.Set("uSphereSizeStepInv", 2f / (Size - 1));
        _normalParam.Set("uSphereScaleOffset", 1f);
        _normalParam.Set("uCubeRadius", Size * 0.5f);

        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, texture);
        GL.TexStorage2D(TextureTarget2d.Texture2D, 1, SizedInternalFormat.Rgba16f, Size, Size);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, texture, 0);
        GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
        GL.Viewport(0, 0, Size, Size);
        program.Use();
        program.Bind("NormalParam", _normalParam);
        GL.BindVertexArray(_quadVao);
        GL.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, 0, 0);
        Unbind();
        return sphere ? _sphereNormalMap = texture : _normalMap = texture;
    }

    private static AglUniformBlock HdrTranslate(AglGLProgram program)
    {
        var block = new AglUniformBlock(program.Block("HDRTranslate") ?? throw new InvalidOperationException("no HDRTranslate block"));
        block.Set("uHDRPower", 4f);       // al::HdrEncode
        block.Set("uDynamicRange", 1024f);
        return block;
    }

    /// <summary>Full-screen passes write every channel as is: no blending (normals have alpha 0), tests or masks.</summary>
    private static void ResetState()
    {
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.StencilTest);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.ScissorTest);
        GL.ColorMask(true, true, true, true);
    }

    private void AttachFaces(int cube, int mip)
    {
        var buffers = new DrawBuffersEnum[6];
        for (int face = 0; face < 6; face++)
        {
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0 + face,
                TextureTarget.TextureCubeMapPositiveX + face, cube, mip);
            buffers[face] = DrawBuffersEnum.ColorAttachment0 + face;
        }
        GL.DrawBuffers(6, buffers);
        int size = Math.Max(1, Size >> mip);
        GL.Viewport(0, 0, size, size);
    }

    private void ClearCube(int cube)
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        for (int mip = 0; mip < Mips; mip++)
        {
            AttachFaces(cube, mip);
            for (int face = 0; face < 6; face++)
                GL.ClearBuffer(ClearBuffer.Color, face, new float[4]);
        }
        Unbind();
    }

    private void Unbind()
    {
        for (int face = 0; face < 6; face++)
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0 + face, TextureTarget.Texture2D, 0, 0);
        GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.BindVertexArray(0);
        GL.UseProgram(0);
    }

    private static void CubeFilter(int mips)
    {
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter, (int)(mips > 1 ? TextureMinFilter.LinearMipmapLinear : TextureMinFilter.Linear));
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMaxLevel, mips - 1);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.Enable(EnableCap.TextureCubeMapSeamless);
    }

    /// <summary>agl's full-screen quad: positions ±0.5 (the shaders double them), texture coordinates with the origin at the top left.</summary>
    private static (int Vao, int Vbo) CreateQuad()
    {
        float[] vertices =
        [
            -0.5f, -0.5f, 0, 0, 1,
             0.5f, -0.5f, 0, 1, 1,
            -0.5f,  0.5f, 0, 0, 0,
             0.5f,  0.5f, 0, 1, 0,
        ];
        int vao = GL.GenVertexArray(), vbo = GL.GenBuffer();
        GL.BindVertexArray(vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.StaticDraw);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 5 * sizeof(float), 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, 5 * sizeof(float), 3 * sizeof(float));
        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        return (vao, vbo);
    }

    public void Dispose()
    {
        foreach (int cube in _composed.Values)
            if (cube != 0) GL.DeleteTexture(cube);
        _composed.Clear();
        GL.DeleteTexture(_blackCube);
        if (_normalMap != 0) GL.DeleteTexture(_normalMap);
        if (_sphereNormalMap != 0) GL.DeleteTexture(_sphereNormalMap);
        foreach (int sphere in _spheres.Values)
            if (sphere != 0) GL.DeleteTexture(sphere);
        _spheres.Clear();
        GL.DeleteFramebuffer(_fbo);
        GL.DeleteVertexArray(_quadVao);
        GL.DeleteBuffer(_quadVbo);
        foreach (var block in new[] { _light, _lightMip, _rim, _normalParam, _faces, _hdr, _roughness })
            block?.Dispose();
    }
}

/// <summary>
/// Restores the bound framebuffer, draw buffers, viewport, program and blend/depth/stencil/cull enables on dispose: for
/// work done lazily in the middle of another pass (e.g. a light map generated on a material's first draw).
/// </summary>
internal readonly struct GLStateScope : IDisposable
{
    private readonly int _framebuffer, _program, _vao;
    private readonly int[] _viewport = new int[4];
    private readonly DrawBuffersEnum[] _drawBuffers = new DrawBuffersEnum[4];
    private readonly (EnableCap Cap, bool On)[] _enables;

    public GLStateScope()
    {
        _framebuffer = GL.GetInteger(GetPName.DrawFramebufferBinding);
        _program = GL.GetInteger(GetPName.CurrentProgram);
        _vao = GL.GetInteger(GetPName.VertexArrayBinding);
        GL.GetInteger(GetPName.Viewport, _viewport);
        for (int i = 0; i < _drawBuffers.Length; i++)
            _drawBuffers[i] = (DrawBuffersEnum)GL.GetInteger(GetPName.DrawBuffer0 + i);
        _enables = new[] { EnableCap.Blend, EnableCap.DepthTest, EnableCap.StencilTest, EnableCap.CullFace, EnableCap.ScissorTest }
            .Select(c => (c, GL.IsEnabled(c))).ToArray();
    }

    public void Dispose()
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _framebuffer);
        if (_framebuffer != 0)
            GL.DrawBuffers(_drawBuffers.Length, _drawBuffers);
        GL.Viewport(_viewport[0], _viewport[1], _viewport[2], _viewport[3]);
        GL.UseProgram(_program);
        GL.BindVertexArray(_vao);
        foreach (var (cap, on) in _enables)
        {
            if (on) GL.Enable(cap);
            else GL.Disable(cap);
        }
    }
}
