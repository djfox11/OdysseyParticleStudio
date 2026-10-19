using System.Numerics;
using OdysseyParticleStudio.Models;
using OdysseyParticleStudio.Smo.Actors;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// The stage cube map from the area's sky: the sky model rendered into a cube around the origin, prefiltered as
/// agl::env::CubeMapFilterImportanceGGX does (alCubeMapImportanceGGX from the romfs source, with agl's sample sets), and
/// HDR-encoded to RGBA8 like the game's cube maps. alComposeLightMap adds it to every light cube, and fog that applies the
/// sky samples it. The game captures the stage itself (geometry and sky); this has only the sky.
/// </summary>
public sealed class SkyCubeCapture : IDisposable
{
    /// <summary>256² with 9 mips, as agl's filter loops (level m has GGX roughness m/8).</summary>
    public const int Size = 256, Mips = 9;

    private readonly AglShaderLibrary _shaders;
    private readonly Dictionary<string, int> _cubes = new(StringComparer.Ordinal);
    private readonly int _fbo, _quadVao, _quadVbo;
    private readonly GLProgram _encode = new(EncodeVertex, EncodeFragment);
    private AglUniformBlock? _faces, _samples, _hdr;

    public SkyCubeCapture(AglShaderLibrary shaders)
    {
        _shaders = shaders;
        _fbo = GL.GenFramebuffer();
        float[] quad = [-0.5f, -0.5f, 0, 0.5f, -0.5f, 0, -0.5f, 0.5f, 0, 0.5f, 0.5f, 0];
        _quadVao = GL.GenVertexArray();
        _quadVbo = GL.GenBuffer();
        GL.BindVertexArray(_quadVao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _quadVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, quad.Length * sizeof(float), quad, BufferUsageHint.StaticDraw);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), 0);
        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
    }

    public string? Error { get; private set; }

    /// <summary>The encoded stage cube for a sky, if already captured.</summary>
    public int Find(string skyName) => _cubes.GetValueOrDefault(skyName);

    /// <summary>
    /// Captures the sky (once per sky name). Returns 0 until every sky mesh has a ready material program, so callers retry
    /// next frame.
    /// </summary>
    public int Capture(string skyName, ActorModel sky, MaterialRenderer materials, MaterialShaderArchive archive, TextureCache textures)
    {
        if (_cubes.TryGetValue(skyName, out int cube))
            return cube;
        if (!MaterialRenderer.TexturesReady(sky.Model, textures))
            return 0; // a capture with textures still decoding would bake a white sky
        using var restore = new GLStateScope();
        int source = GL.GenTexture();
        try
        {
            GL.BindTexture(TextureTarget.TextureCubeMap, source);
            GL.TexStorage2D(TextureTarget2d.TextureCubeMap, Mips, SizedInternalFormat.Rgba16f, Size, Size);
            CubeFilter(Mips);
            if (!RenderSky(source, sky, materials, archive, textures))
                return 0;
            GL.BindTexture(TextureTarget.TextureCubeMap, source);
            GL.GenerateMipmap(GenerateMipmapTarget.TextureCubeMap);

            int filtered = GL.GenTexture();
            GL.BindTexture(TextureTarget.TextureCubeMap, filtered);
            GL.TexStorage2D(TextureTarget2d.TextureCubeMap, Mips, SizedInternalFormat.Rgba16f, Size, Size);
            CubeFilter(Mips);
            Filter(source, filtered);

            cube = GL.GenTexture();
            GL.BindTexture(TextureTarget.TextureCubeMap, cube);
            GL.TexStorage2D(TextureTarget2d.TextureCubeMap, Mips, SizedInternalFormat.Rgba8, Size, Size);
            CubeFilter(Mips);
            Encode(filtered, cube);
            if (Environment.GetEnvironmentVariable("OPS_LIGHTMAP_DUMP") == "1")
                Dump(skyName, source, filtered, cube);
            GL.DeleteTexture(filtered);
            Error = null;
            return _cubes[skyName] = cube;
        }
        catch (InvalidOperationException ex)
        {
            Error = ex.Message;
            return _cubes[skyName] = 0;
        }
        finally
        {
            GL.DeleteTexture(source);
            GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        }
    }

    /// <summary>
    /// The sky into mip 0 of each face, with a camera per face whose clip position (x, y) looks along the direction
    /// <see cref="MaterialLightMaps.FaceRays"/> gives that texel (agl's cube layout). Those bases are mirrored, which flips
    /// winding, so the sky is drawn double-sided.
    /// </summary>
    private bool RenderSky(int cube, ActorModel sky, MaterialRenderer materials, MaterialShaderArchive archive, TextureCache textures)
    {
        var pose = new Pose(sky.Model.Skeleton);
        const float near = 1, far = 1_000_000;
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, near, far);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        GL.Disable(EnableCap.ScissorTest);
        bool complete = true;
        materials.DoubleSided = true;
        try
        {
            for (int face = 0; face < 6; face++)
            {
                var m = MaterialLightMaps.FaceRays[face];
                var a = new Vector3(m[0].X, m[1].X, m[2].X); // screen x
                var b = new Vector3(m[0].Y, m[1].Y, m[2].Y); // screen y
                var c = new Vector3(m[0].Z, m[1].Z, m[2].Z); // forward
                // View: world → (d·a, d·b, −d·c), so a perspective projection puts direction sx·a + sy·b + c at (sx, sy).
                var view = new Matrix4x4(a.X, b.X, -c.X, 0, a.Y, b.Y, -c.Y, 0, a.Z, b.Z, -c.Z, 0, 0, 0, 0, 1);
                var camera = new ParticleCamera(view, projection, Vector3.Zero, a, b, c, near, far);
                GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
                    TextureTarget.TextureCubeMapPositiveX + face, cube, 0);
                GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
                GL.Viewport(0, 0, Size, Size);
                GL.ClearColor(0, 0, 0, 0);
                GL.Clear(ClearBufferMask.ColorBufferBit);
                materials.BeginFrame(camera, Size, Size);
                var drawn = materials.Draw(sky.Model, pose, Matrix4x4.Identity, _ => true, archive, textures,
                    pass: MaterialPass.Opaque, background: true);
                complete &= drawn.Count == sky.Model.Meshes.Count;
            }
        }
        finally
        {
            materials.DoubleSided = false;
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, 0, 0);
        }
        return complete;
    }

    /// <summary>alCubeMapImportanceGGX per level, with the samples agl's CubeMapFilterImportanceGGX::calcGPU computes.</summary>
    private void Filter(int source, int destination)
    {
        var program = _shaders.Get("alCubeMapShader", "alCubeMapImportanceGGX", new Dictionary<string, string>
        {
            ["NUM_SAMPLES"] = "32",
            ["MAX_SAMPLES"] = "32",
            ["USING_HDR_TO_LDR_ENCODE"] = "0",
        }) ?? throw new InvalidOperationException(_shaders.Failures.LastOrDefault().Value ?? "alCubeMapImportanceGGX unavailable");
        _faces ??= new AglUniformBlock(program.Block("CubeFaceViewArray") ?? throw new InvalidOperationException("no CubeFaceViewArray"));
        string[] names = ["uProjViewInvPosX", "uProjViewInvNegX", "uProjViewInvPosY", "uProjViewInvNegY", "uProjViewInvPosZ", "uProjViewInvNegZ"];
        for (int face = 0; face < 6; face++)
            _faces.SetRows(names[face], MaterialLightMaps.FaceRays[face]);
        _samples ??= new AglUniformBlock(program.Block("Samples") ?? throw new InvalidOperationException("no Samples block"));
        if (program.Block("HDRTranslate") is { } hdrLayout)
        {
            _hdr ??= new AglUniformBlock(hdrLayout);
            _hdr.Set("uHDRPower", 4f);
            _hdr.Set("uDynamicRange", 1024f);
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        ResetState();
        program.Use();
        program.Bind("CubeFaceViewArray", _faces);
        if (_hdr != null) program.Bind("HDRTranslate", _hdr);
        program.BindTexture("uTexCube", TextureTarget.TextureCubeMap, source);
        for (int mip = 0; mip < Mips; mip++)
        {
            var samples = GgxSamples(mip, Size);
            float total = samples.Sum(s => s.Weight);
            _samples.Set("uInvTotalWeight", total > 0 ? 1 / total : 0);
            for (int i = 0; i < 32; i++)
            {
                var s = i < samples.Count ? samples[i] : default;
                _samples.Set("uSampleDir", s.Direction, i);
                _samples.Set("uMipLevel", s.Level, i);
                _samples.Set("uWeight", s.Weight, i);
            }
            program.Bind("Samples", _samples);
            AttachFaces(destination, mip);
            GL.BindVertexArray(_quadVao);
            GL.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
        }
        DetachFaces();
    }

    /// <summary>
    /// agl's sample set for level <paramref name="mip"/>: GGX (α = (m/8)²) importance samples from Hammersley points,
    /// taking more points until <c>target</c> have N·L &gt; 0 (1 at level 0, else 32), each with the source level
    /// 0.5·log2(Ωs/Ωp) + 1 (Ωs = 1/(N·pdf), Ωp = 4π/(6·size²)) and weight N·L.
    /// </summary>
    public static List<(Vector3 Direction, float Level, float Weight)> GgxSamples(int mip, int size)
    {
        if (mip == 0)
            return [(Vector3.UnitZ, 0, 1)]; // level 0 isn't filtered: the texel itself
        const int target = 32;
        float roughness = mip * 0.125f;
        float a2 = roughness * roughness * roughness * roughness;
        int count = target;
        while (true)
        {
            int valid = 0;
            for (int i = 0; i < count; i++)
                if (Sample(i, count, a2).L.Z > 0) valid++;
            if (valid >= target) break;
            count++;
        }
        float omegaP = 4 * MathF.PI / (6f * size * size);
        var samples = new List<(Vector3, float, float)>();
        for (int i = 0; i < count && samples.Count < target; i++)
        {
            var (l, cosTheta) = Sample(i, count, a2);
            if (l.Z <= 0)
                continue;
            float t = cosTheta * cosTheta * (a2 - 1) + 1;
            float d = a2 / (MathF.PI * t * t);
            float pdf = d * cosTheta / (4 * cosTheta);
            float omegaS = 1 / (target * pdf);
            float level = MathF.Max(0.5f * MathF.Log2(omegaS / omegaP) + 1, 0);
            samples.Add((l, level, l.Z));
        }
        return samples;
    }

    private static (Vector3 L, float CosTheta) Sample(int i, int count, float a2)
    {
        uint bits = (uint)i;
        bits = (bits << 16) | (bits >> 16);
        bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
        bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
        bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
        bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
        float u = bits * 2.3283064e-10f;
        float phi = 2 * MathF.PI * i / count;
        float cosTheta = MathF.Sqrt((1 - u) / (1 + (a2 - 1) * u));
        float sinTheta = MathF.Sqrt(1 - cosTheta * cosTheta);
        var h = new Vector3(sinTheta * MathF.Cos(phi), sinTheta * MathF.Sin(phi), cosTheta);
        var l = 2 * h.Z * h - Vector3.UnitZ; // reflect V = N = +Z about H
        return (l, cosTheta);
    }

    /// <summary>HDR → the RGBA8 encoding (alHdrUtil CalcHdrToLdr, power 4, range 1024) at every level.</summary>
    private void Encode(int source, int destination)
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        ResetState();
        _encode.Use();
        _encode.Set("uSource", 0);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.TextureCubeMap, source);
        for (int mip = 0; mip < Mips; mip++)
        {
            _encode.Set("uLevel", (float)mip);
            AttachFaces(destination, mip);
            GL.BindVertexArray(_quadVao);
            GL.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
        }
        DetachFaces();
    }

    /// <summary>Diagnostic (OPS_LIGHTMAP_DUMP=1): mean colour of each stage, per level, over all faces.</summary>
    private static void Dump(string name, int source, int filtered, int encoded)
    {
        foreach (int mip in new[] { 0, 4, 8 })
        {
            int size = Math.Max(1, Size >> mip);
            Vector3 Mean(int texture, bool decode)
            {
                var sum = Vector3.Zero;
                GL.BindTexture(TextureTarget.TextureCubeMap, texture);
                for (int face = 0; face < 6; face++)
                {
                    var px = new float[size * size * 4];
                    GL.GetTexImage(TextureTarget.TextureCubeMapPositiveX + face, mip, PixelFormat.Rgba, PixelType.Float, px);
                    for (int i = 0; i < size * size; i++)
                    {
                        var c = new Vector3(px[i * 4], px[i * 4 + 1], px[i * 4 + 2]);
                        sum += decode ? c * MathF.Pow(px[i * 4 + 3], 4) * 1024 : c;
                    }
                }
                return sum / (6 * size * size);
            }
            Console.WriteLine($"skycube {name} mip {mip}: source {Mean(source, false)} filtered {Mean(filtered, false)} encoded {Mean(encoded, true)}");
        }
    }

    private static void ResetState()
    {
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.StencilTest);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.ScissorTest);
    }

    private static void AttachFaces(int cube, int mip)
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

    private static void DetachFaces()
    {
        for (int face = 0; face < 6; face++)
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0 + face, TextureTarget.Texture2D, 0, 0);
    }

    private static void CubeFilter(int mips)
    {
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMaxLevel, mips - 1);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.Enable(EnableCap.TextureCubeMapSeamless);
    }

    private const string EncodeVertex = """
        #version 450 core
        layout(location = 0) in vec3 aPosition;
        out vec2 vScreen;
        void main() { gl_Position = vec4(aPosition.xy * 2.0, 0.0, 1.0); vScreen = aPosition.xy * 2.0; }
        """;

    // Per face, the texel's own direction (agl layout, as MaterialLightMaps.FaceRays), sampled at the same level of the
    // float cube (fetched with z negated, as agl's fetches do), then CalcHdrToLdr.
    private const string EncodeFragment = """
        #version 450 core
        in vec2 vScreen;
        uniform samplerCube uSource;
        uniform float uLevel;
        layout(location = 0) out vec4 oFace[6];
        vec4 encode(vec3 hdr)
        {
            float head = max(max(hdr.r, hdr.g), hdr.b);
            head += fract(1.0 - head * 4.0) * 0.25;
            head = max(head, 1.0 / 256.0);
            return vec4(hdr / head, pow(clamp(head / 1024.0, 0.0, 1.0), 1.0 / 4.0));
        }
        vec3 fetch(vec3 d) { return textureLod(uSource, vec3(d.x, d.y, -d.z), uLevel).rgb; }
        void main()
        {
            float x = vScreen.x, y = vScreen.y;
            oFace[0] = encode(fetch(vec3(1.0, -y, x)));
            oFace[1] = encode(fetch(vec3(-1.0, -y, -x)));
            oFace[2] = encode(fetch(vec3(x, 1.0, -y)));
            oFace[3] = encode(fetch(vec3(x, -1.0, y)));
            oFace[4] = encode(fetch(vec3(x, -y, -1.0)));
            oFace[5] = encode(fetch(vec3(-x, -y, 1.0)));
        }
        """;

    public void Dispose()
    {
        foreach (int cube in _cubes.Values)
            if (cube != 0) GL.DeleteTexture(cube);
        _cubes.Clear();
        GL.DeleteFramebuffer(_fbo);
        GL.DeleteVertexArray(_quadVao);
        GL.DeleteBuffer(_quadVbo);
        _encode.Dispose();
        foreach (var block in new[] { _faces, _samples, _hdr })
            block?.Dispose();
    }
}
