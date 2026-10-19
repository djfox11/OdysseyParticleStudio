using System.Numerics;
using EffectLibrary;
using EffectLibrary.EFT2;
using OdysseyParticleStudio.Sim;
using OdysseyParticleStudio.Vfx;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

public sealed record ParticleCamera(Matrix4x4 View, Matrix4x4 Projection, Vector3 Position, Vector3 Right, Vector3 Up, Vector3 Forward, float Near, float Far)
{
    public Matrix4x4 ViewProjection => View * Projection;
}

public enum BackgroundPreset { Dark, Grey, Sky, Black, White }

/// <summary>How HDR colour reaches the screen.</summary>
public enum Tonemapping
{
    /// <summary>ACES filmic curve (soft highlights).</summary>
    Aces,
    /// <summary>Clamp and sRGB-encode, as Cafe Shader Studio displays its models.</summary>
    Clamp,
}

public sealed class ParticleRenderOptions
{
    public BackgroundPreset Background { get; set; } = BackgroundPreset.Dark;
    public float Exposure { get; set; } = 1f;
    public Tonemapping Tonemapping { get; set; } = Tonemapping.Aces;
    public bool Grid { get; set; } = true;
    public float GridSpacing { get; set; } = 10f;
    public bool ShowDistortion { get; set; }

    /// <summary>The scene draws its own background (a sky): the backdrop keeps only the grid.</summary>
    public bool SceneBackground { get; set; }

    /// <summary>The area lighting effects see (scene block: exposure, light, fog); null for neutral values.</summary>
    public SceneLighting? Scene { get; set; }

    /// <summary>Replaces the tonemap (e.g. the game's alHdrCompose for an area preset); null or false uses <see cref="Tonemapping"/>.</summary>
    public ISceneCompose? Compose { get; set; }

    /// <summary>Render with the game's own translated shaders where they compile; otherwise the generic shaders.</summary>
    public bool UseGameShaders { get; set; } = true;
}

/// <summary>How an emitter was drawn in the last frame.</summary>
public sealed record EmitterRenderStatus(bool UsedGameShader, GameShaderState State, string? Error);

/// <summary>
/// The scene's render targets while a scene callback draws: the HDR light buffer (colour 0), and SMO's G-buffer layout for
/// the material shaders: world normal (colour 1, octahedral), base colour with packed roughness/metalness (colour 3; colour
/// 2, the linear depth output, is left unbound and derived from the depth buffer instead), depth/stencil.
/// </summary>
public sealed class SceneTargets(ParticleRenderer renderer)
{
    public int Width { get; internal set; }
    public int Height { get; internal set; }
    public int Framebuffer { get; internal set; }
    public int LightBuffer { get; internal set; }
    public int WorldNormal { get; internal set; }
    public int BaseColor { get; internal set; }
    public int DepthStencil { get; internal set; }

    /// <summary>
    /// Normalized linear depth (0 near, 1 far), upright as OpenGL stores it, for agl passes compiled from source (their GL
    /// path); valid after <see cref="ResolveDepth"/>. The particle shaders get an upside-down copy.
    /// </summary>
    public int LinearDepth { get; internal set; }

    internal bool DepthResolved { get; set; }

    /// <summary>Draw to the light buffer and G-buffer (opaque materials).</summary>
    public void BindGBuffer()
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, Framebuffer);
        GL.DrawBuffers(4, [DrawBuffersEnum.ColorAttachment0, DrawBuffersEnum.ColorAttachment1, DrawBuffersEnum.None, DrawBuffersEnum.ColorAttachment3]);
        GL.Viewport(0, 0, Width, Height);
    }

    /// <summary>Draw to the light buffer only.</summary>
    public void BindLightBuffer()
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, Framebuffer);
        GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
        GL.Viewport(0, 0, Width, Height);
    }

    /// <summary>Linearises the depth drawn so far (for deferred passes and soft particles); rebinds the light buffer.</summary>
    public void ResolveDepth(ParticleCamera camera)
    {
        renderer.LinearizeDepth(camera);
        DepthResolved = true;
        BindLightBuffer();
    }
}

/// <summary>One emitter's particles, ready to draw: per-instance data plus textures and samplers.</summary>
public sealed class EmitterBatch
{
    public const int FloatsPerInstance = 40;

    public required EmitterDefinition Definition { get; init; }
    public required IReadOnlyList<SimParticle> Particles { get; init; }
    public required EmitterState State { get; init; }
    public int Count => Particles.Count;
    public required GpuTexture?[] Textures { get; init; }
    public required TextureSampler?[] Samplers { get; init; }
    public PrimitiveEntry? Mesh { get; init; }

    /// <summary>For stripe emitters: the ribbons to draw with the game's stripe shader instead of the particles.</summary>
    public IReadOnlyList<Stripe>? Stripes { get; init; }

    /// <summary>The effect's own frame when batches from effects started at different times are drawn together.</summary>
    public float? Frame { get; init; }
    public Matrix4x4 EmitterTransform => State.Transform;

    private float[]? _genericInstances;

    /// <summary>Instance data for the generic shaders, packed on first use.</summary>
    public float[] GenericInstances => _genericInstances ??= Pack(Definition, Particles);

    /// <summary>Packs evaluated particles into instance data (layout matches the vertex shader's attributes 4–13).</summary>
    public static float[] Pack(EmitterDefinition def, IReadOnlyList<SimParticle> particles)
    {
        var data = new float[particles.Count * FloatsPerInstance];
        for (int i = 0; i < particles.Count; i++)
        {
            var p = particles[i];
            int o = i * FloatsPerInstance;
            void Put(Vector4 v) { data[o] = v.X; data[o + 1] = v.Y; data[o + 2] = v.Z; data[o + 3] = v.W; o += 4; }
            Put(new Vector4(p.Position, 1));
            Put(new Vector4(p.Velocity, 0));
            Put(new Vector4(p.Scale, 0));
            Put(new Vector4(p.Rotation, 0));
            Put(p.Color0);
            Put(p.Color1);
            var uv0 = ParticleTexturing.Evaluate(def, p, 0);
            var uv1 = ParticleTexturing.Evaluate(def, p, 1);
            var uv2 = ParticleTexturing.Evaluate(def, p, 2);
            Put(new Vector4(uv0.A, uv0.B.X, uv0.B.Y));
            Put(new Vector4(uv1.A, uv1.B.X, uv1.B.Y));
            Put(new Vector4(uv2.A, uv2.B.X, uv2.B.Y));
            Put(new Vector4(uv0.Rotation, uv1.Rotation, uv2.Rotation, 0));
        }
        return data;
    }
}

/// <summary>
/// Renders particle batches into an offscreen HDR target (RGBA16F) and tonemaps it (exposure + ACES + gamma)
/// into an RGBA8 texture for ImGui. Each emitter is one instanced draw with its own blend/depth/cull state.
/// </summary>
public sealed class ParticleRenderer : IDisposable
{
    private const int MirrorClampToEdge = 0x8743;

    private readonly GLProgram _particles = new(ParticleShaders.Vertex, ParticleShaders.Fragment);
    private readonly GLProgram _background = new(ParticleShaders.BackgroundVertex, ParticleShaders.BackgroundFragment);
    private readonly GLProgram _tonemap = new(ParticleShaders.BackgroundVertex, ParticleShaders.TonemapFragment);
    private readonly GLProgram _linearize = new(ParticleShaders.BackgroundVertex, ParticleShaders.LinearDepthFragment);
    private readonly GLProgram _lines = new(ParticleShaders.LineVertex, ParticleShaders.LineFragment);
    private readonly Dictionary<PrimitiveEntry, (int Vao, int IndexCount)> _meshVaos = new();
    private readonly Dictionary<(WrapMode, WrapMode, byte), int> _samplers = new();
    private readonly int _instanceVbo;
    private readonly int _quadVao;
    private readonly int _emptyVao;
    private readonly int _whiteTexture;
    private readonly GameShaderCache _gameShaders = new();
    private readonly GameShaderPass _gamePass;
    private readonly Dictionary<EmitterNode, EmitterRenderStatus> _status = new(ReferenceEqualityComparer.Instance);
    private int _gridVao, _gridVbo, _gridVertexCount;
    private float _gridSpacing = -1;
    private int _hdrFbo, _hdrColor, _depthTexture, _ldrFbo, _ldrColor, _linearDepth, _linearFbo, _width, _height;
    private int _gbufNormal, _gbufBase, _composeColor, _composeFbo, _linearDepthUpright, _backdrop, _backdropFbo;
    private readonly SceneTargets _targets;

    public int OutputTexture => _ldrColor;

    /// <summary>Draw calls, instances, emitters drawn with game shaders, and hidden distortion emitters in the last frame.</summary>
    public (int Draws, int Instances, int GameShaderDraws, int SkippedDistortion) LastStats { get; private set; }

    /// <summary>Per-emitter outcome of the last frame (game shader used, or why not).</summary>
    public IReadOnlyDictionary<EmitterNode, EmitterRenderStatus> Status => _status;

    /// <summary>Shader variations still being translated or compiled.</summary>
    public int PendingShaders => _gameShaders.PendingCount;

    /// <summary>Lighting inputs shared by particle and model material shaders (CSS's environment cube and light).</summary>
    public MaterialEnvironment Environment { get; }

    /// <summary>The game-shader programs; pump it once per frame.</summary>
    public GameShaderCache GameShaders => _gameShaders;

    public ParticleRenderer()
    {
        _instanceVbo = GL.GenBuffer();
        _quadVao = CreateQuadVao();
        _emptyVao = GL.GenVertexArray();
        _whiteTexture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _whiteTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, new byte[] { 255, 255, 255, 255 });
        GL.BindTexture(TextureTarget.Texture2D, 0);
        Environment = new MaterialEnvironment();
        _gamePass = new GameShaderPass(_whiteTexture, Environment);
        _targets = new SceneTargets(this);
    }

    /// <param name="frame">Effect frame for batches that don't carry their own (<see cref="EmitterBatch.Frame"/>).</param>
    /// <param name="drawScene">Draws scene geometry (e.g. an actor model) into the HDR target before the particles, so
    /// particles depth-test against it and distortion refracts it. It gets the G-buffer targets for deferred lighting.</param>
    public void Render(IReadOnlyList<EmitterBatch> batches, ParticleCamera camera, int width, int height, ParticleRenderOptions options, float frame,
        Action<ParticleCamera, SceneTargets>? drawScene = null)
    {
        EnsureTargets(Math.Max(1, width), Math.Max(1, height));
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _hdrFbo);
        GL.Viewport(0, 0, _width, _height);
        GL.Disable(EnableCap.ScissorTest);
        GL.DrawBuffers(4, [DrawBuffersEnum.ColorAttachment0, DrawBuffersEnum.ColorAttachment1, DrawBuffersEnum.None, DrawBuffersEnum.ColorAttachment3]);
        GL.ClearColor(0, 0, 0, 0);
        GL.ClearStencil(0);
        GL.StencilMask(0xFF);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit | ClearBufferMask.StencilBufferBit);
        GL.DrawBuffer(DrawBufferMode.ColorAttachment0);

        // With the game's compose, the backdrop and grid stay out of the HDR scene (its tone curve would crush them): they're
        // drawn to their own target and the composed scene is laid over them by its coverage (alpha).
        var viewProj = camera.ViewProjection;
        if (options.Compose != null)
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _backdropFbo);
            GL.Clear(ClearBufferMask.ColorBufferBit);
        }
        if (!(options.SceneBackground && options.Compose != null))
            DrawBackground(options.Background);
        if (options.Grid)
            DrawGrid(viewProj, options.GridSpacing);
        if (options.Compose != null)
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _hdrFbo);
            GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
        }
        if (drawScene != null)
        {
            _targets.DepthResolved = false;
            drawScene(camera, _targets);
            GL.Disable(EnableCap.StencilTest);
            if (!_targets.DepthResolved)
                LinearizeDepth(camera);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _hdrFbo);
            GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
            GL.Viewport(0, 0, _width, _height);
        }

        int draws = 0, instances = 0, skipped = 0, gameDraws = 0;
        if (options.UseGameShaders)
        {
            _gamePass.BeginFrame(camera, _width, _height, _hdrColor, drawScene != null ? _linearDepth : 0, options.Scene);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _hdrFbo);
        }
        _status.Clear();
        _particles.Use();
        _particles.SetMatrix("uViewProj", viewProj);
        _particles.Set("uCamPos", camera.Position);
        _particles.Set("uCamRight", camera.Right);
        _particles.Set("uCamUp", camera.Up);
        _particles.Set("uCamForward", camera.Forward);
        _particles.Set("uTex0", 0);
        _particles.Set("uTex1", 1);
        _particles.Set("uTex2", 2);

        foreach (var batch in batches)
        {
            var d = batch.Definition.Data;
            if (batch.Count == 0 || d.EmitterInfo.IsParticleDraw == 0)
                continue;
            if (d.Combiner?.ShaderType == 1 && !options.ShowDistortion)
            {
                skipped++;
                continue;
            }
            SetRenderState(batch);
            BindEmitterTextures(batch);
            GameShaderProgram? program = null;
            if (options.UseGameShaders)
            {
                program = _gameShaders.Get(batch.Definition.Node.Set.Resource, d.ShaderReferences.ShaderIndex, out var state, out var error);
                _status[batch.Definition.Node] = new EmitterRenderStatus(program != null, state, error);
            }
            if (program != null && batch.Stripes != null)
            {
                _gamePass.DrawStripes(batch, program, batch.Frame ?? frame);
                gameDraws++;
            }
            else if (program != null)
            {
                _gamePass.Draw(batch, program, batch.Frame ?? frame);
                gameDraws++;
            }
            else
                DrawGeneric(batch);
            draws++;
            instances += batch.Count;
        }

        // Restore state ImGui expects.
        GL.DepthMask(true);
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.Blend);
        for (int unit = 0; unit < 3; unit++)
            GL.BindSampler(unit, 0);
        GL.ActiveTexture(TextureUnit.Texture0);

        Tonemap(options.Exposure, options.Tonemapping, options.Compose);
        GL.BindVertexArray(0);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        LastStats = (draws, instances, gameDraws, skipped);
    }

    private static void SetRenderState(EmitterBatch batch)
    {
        var rs = batch.Definition.Data.RenderState;

        // Blend: 0 alpha, 1 additive (the only two SMO uses); others follow eft's names.
        GL.Enable(EnableCap.Blend);
        switch (rs.BlendType)
        {
            // Additive effects leave the target's alpha (scene coverage) alone.
            case 1: GL.BlendEquation(BlendEquationMode.FuncAdd); GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.One, BlendingFactorSrc.Zero, BlendingFactorDest.One); break;
            case 2: GL.BlendEquation(BlendEquationMode.FuncReverseSubtract); GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One); break;
            case 3: GL.BlendEquation(BlendEquationMode.FuncAdd); GL.BlendFunc(BlendingFactor.Zero, BlendingFactor.SrcColor); break;
            case 4: GL.BlendEquation(BlendEquationMode.FuncAdd); GL.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcColor); break;
            default: GL.BlendEquation(BlendEquationMode.FuncAdd); GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha); break;
        }
        if (rs.IsDepthTest) { GL.Enable(EnableCap.DepthTest); GL.DepthFunc(DepthFunction.Lequal); }
        else GL.Disable(EnableCap.DepthTest);
        GL.DepthMask(rs.IsDepthMask);
        switch (rs.DisplaySide)
        {
            case 1: GL.Enable(EnableCap.CullFace); GL.CullFace(CullFaceMode.Back); break;
            case 2: GL.Enable(EnableCap.CullFace); GL.CullFace(CullFaceMode.Front); break;
            default: GL.Disable(EnableCap.CullFace); break;
        }
    }

    /// <summary>Emitter textures on units 0–2 with their sampler state (shared by both render paths).</summary>
    private void BindEmitterTextures(EmitterBatch batch)
    {
        for (int slot = 0; slot < 3; slot++)
        {
            GL.ActiveTexture(TextureUnit.Texture0 + slot);
            var tex = batch.Textures[slot];
            var sampler = batch.Samplers[slot];
            if (tex != null)
            {
                tex.SetView(true, true, true, true, 0, false);
                GL.BindTexture(TextureTarget.Texture2D, tex.Handle);
            }
            else
                GL.BindTexture(TextureTarget.Texture2D, _whiteTexture);
            GL.BindSampler(slot, sampler != null ? GetSampler(sampler) : 0);
        }
    }

    private void DrawGeneric(EmitterBatch batch)
    {
        var d = batch.Definition.Data;
        var rs = d.RenderState;
        var combiner = d.Combiner;
        int texCount = batch.Samplers[2] != null ? 3 : batch.Samplers[1] != null ? 2 : batch.Samplers[0] != null ? 1 : 0;
        _particles.Use();

        _particles.Set("uTexCount", texCount);
        static int IsNormalMap(GpuTexture? t) => t is { Format: { IsSigned: true, Kind: Vfx.Textures.TexelKind.BC5 } } ? 1 : 0;
        GL.Uniform3(_particles.Uniform("uNormalMap"), IsNormalMap(batch.Textures[0]), IsNormalMap(batch.Textures[1]), IsNormalMap(batch.Textures[2]));
        GL.Uniform3(_particles.Uniform("uSquareRgb"),
            batch.Samplers[0]?.IsSquareRgb ?? 0, batch.Samplers[1]?.IsSquareRgb ?? 0, batch.Samplers[2]?.IsSquareRgb ?? 0);
        _particles.Set("uColorProcess", combiner?.ColorCombinerProcess ?? 1);
        _particles.Set("uAlphaProcess", combiner?.AlphaCombinerProcess ?? 0);
        GL.Uniform2(_particles.Uniform("uColorBlend"), combiner?.Texture1ColorBlend ?? 0, combiner?.Texture2ColorBlend ?? 0);
        GL.Uniform2(_particles.Uniform("uAlphaBlend"), combiner?.Texture1AlphaBlend ?? 0, combiner?.Texture2AlphaBlend ?? 0);
        _particles.Set("uAlphaThreshold", rs.IsAlphaTest ? d.EmitterStatic.AlphaThreshold : -1f);
        _particles.Set("uBillboard", d.ParticleData.BillboardType);
        GL.Uniform2(_particles.Uniform("uPivot"), d.EmitterStatic.CenterX, d.EmitterStatic.CenterY);
        SetEmitterRotation(batch.EmitterTransform);

        GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, batch.Count * EmitterBatch.FloatsPerInstance * sizeof(float), batch.GenericInstances, BufferUsageHint.StreamDraw);

        if (batch.Mesh != null && TryGetMeshVao(batch.Mesh) is { } mesh)
        {
            _particles.Set("uMesh", 1);
            GL.BindVertexArray(mesh.Vao);
            GL.DrawElementsInstanced(PrimitiveType.Triangles, mesh.IndexCount, DrawElementsType.UnsignedInt, IntPtr.Zero, batch.Count);
        }
        else
        {
            _particles.Set("uMesh", 0);
            GL.BindVertexArray(_quadVao);
            GL.DrawElementsInstanced(PrimitiveType.Triangles, 6, DrawElementsType.UnsignedInt, IntPtr.Zero, batch.Count);
        }
        // Element-buffer bindings are VAO state: leave none bound so later buffer setup can't overwrite this VAO's.
        GL.BindVertexArray(0);
    }

    private unsafe void SetEmitterRotation(Matrix4x4 m)
    {
        // Rows of a System.Numerics matrix are the images of the X/Y/Z axes; GLSL reads them as columns.
        var x = Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13));
        var y = Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23));
        var z = Vector3.Normalize(new Vector3(m.M31, m.M32, m.M33));
        float* r = stackalloc float[] { x.X, x.Y, x.Z, y.X, y.Y, y.Z, z.X, z.Y, z.Z };
        GL.UniformMatrix3(_particles.Uniform("uEmitterRot"), 1, false, r);
    }

    private int GetSampler(TextureSampler s)
    {
        var key = (s.WrapU, s.WrapV, s.Filter);
        if (_samplers.TryGetValue(key, out int sampler))
            return sampler;
        sampler = GL.GenSampler();
        static int Wrap(WrapMode w) => w switch
        {
            WrapMode.Repeat => (int)TextureWrapMode.Repeat,
            WrapMode.ClampEdge => (int)TextureWrapMode.ClampToEdge,
            WrapMode.MirrorOnce => MirrorClampToEdge,
            _ => (int)TextureWrapMode.MirroredRepeat,
        };
        GL.SamplerParameter(sampler, SamplerParameterName.TextureWrapS, Wrap(s.WrapU));
        GL.SamplerParameter(sampler, SamplerParameterName.TextureWrapT, Wrap(s.WrapV));
        bool nearest = s.Filter == 1;
        GL.SamplerParameter(sampler, SamplerParameterName.TextureMinFilter, (int)(nearest ? TextureMinFilter.NearestMipmapNearest : TextureMinFilter.LinearMipmapLinear));
        GL.SamplerParameter(sampler, SamplerParameterName.TextureMagFilter, (int)(nearest ? TextureMagFilter.Nearest : TextureMagFilter.Linear));
        _samplers[key] = sampler;
        return sampler;
    }

    private void DrawBackground(BackgroundPreset preset)
    {
        var (top, bottom) = preset switch
        {
            BackgroundPreset.Grey => (new Vector3(0.20f), new Vector3(0.12f)),
            BackgroundPreset.Sky => (new Vector3(0.18f, 0.42f, 0.95f), new Vector3(0.62f, 0.78f, 0.95f)),
            BackgroundPreset.Black => (Vector3.Zero, Vector3.Zero),
            BackgroundPreset.White => (new Vector3(0.9f), new Vector3(0.8f)),
            _ => (new Vector3(0.012f, 0.014f, 0.02f), new Vector3(0.003f, 0.004f, 0.006f)),
        };
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.Blend);
        GL.DepthMask(false);
        _background.Use();
        _background.Set("uTop", top);
        _background.Set("uBottom", bottom);
        GL.BindVertexArray(_emptyVao);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
        GL.DepthMask(true);
    }

    private void DrawGrid(Matrix4x4 viewProj, float spacing)
    {
        if (spacing != _gridSpacing)
            BuildGrid(spacing);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Lequal);
        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        GL.DepthMask(false);
        _lines.Use();
        _lines.SetMatrix("uViewProj", viewProj);
        GL.BindVertexArray(_gridVao);
        GL.DrawArrays(PrimitiveType.Lines, 0, _gridVertexCount);
        GL.DepthMask(true);
    }

    private void BuildGrid(float spacing)
    {
        _gridSpacing = spacing;
        const int lines = 10;
        float extent = spacing * lines;
        var v = new List<float>();
        void Line(Vector3 a, Vector3 b, Vector4 c)
        {
            v.AddRange([a.X, a.Y, a.Z, c.X, c.Y, c.Z, c.W, b.X, b.Y, b.Z, c.X, c.Y, c.Z, c.W]);
        }
        var minor = new Vector4(0.6f, 0.65f, 0.75f, 0.08f);
        var major = new Vector4(0.6f, 0.65f, 0.75f, 0.2f);
        for (int i = -lines; i <= lines; i++)
        {
            float o = i * spacing;
            var c = i == 0 ? major : minor;
            Line(new Vector3(o, 0, -extent), new Vector3(o, 0, extent), c);
            Line(new Vector3(-extent, 0, o), new Vector3(extent, 0, o), c);
        }
        float axis = spacing * 2;
        Line(Vector3.Zero, new Vector3(axis, 0, 0), new Vector4(0.95f, 0.3f, 0.3f, 1));
        Line(Vector3.Zero, new Vector3(0, axis, 0), new Vector4(0.3f, 0.85f, 0.45f, 1));
        Line(Vector3.Zero, new Vector3(0, 0, axis), new Vector4(0.3f, 0.5f, 0.95f, 1));

        if (_gridVao == 0)
        {
            _gridVao = GL.GenVertexArray();
            _gridVbo = GL.GenBuffer();
        }
        GL.BindVertexArray(_gridVao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _gridVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, v.Count * sizeof(float), v.ToArray(), BufferUsageHint.StaticDraw);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 7 * sizeof(float), 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, 7 * sizeof(float), 3 * sizeof(float));
        GL.BindVertexArray(0);
        _gridVertexCount = v.Count / 7;
    }

    /// <summary>Scene depth → normalized linear depth for the game shaders' soft particles and occlusion tests.</summary>
    internal void LinearizeDepth(ParticleCamera camera)
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _linearFbo);
        GL.Viewport(0, 0, _width, _height);
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.CullFace);
        GL.DrawBuffers(2, [DrawBuffersEnum.ColorAttachment0, DrawBuffersEnum.ColorAttachment1]);
        _linearize.Use();
        _linearize.Set("uDepth", 0);
        _linearize.Set("uNear", camera.Near);
        _linearize.Set("uFar", camera.Far);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, _depthTexture);
        GL.BindVertexArray(_emptyVao);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
        GL.BindTexture(TextureTarget.Texture2D, 0);
    }

    private void Tonemap(float exposure, Tonemapping mode, ISceneCompose? compose)
    {
        int source = _hdrColor, shaderMode = mode == Tonemapping.Clamp ? 1 : 0;
        if (compose != null)
        {
            // The game's compose writes linear display values into an sRGB render target (the hardware encodes them);
            // here it renders to a float target, and the composite pass below lays it over the backdrop and encodes.
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _composeFbo);
            GL.Viewport(0, 0, _width, _height);
            if (compose.Compose(_hdrColor, _width, _height))
                (source, exposure, shaderMode) = (_composeColor, 1, 2);
        }
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _ldrFbo);
        GL.Viewport(0, 0, _width, _height);
        _tonemap.Use();
        _tonemap.Set("uExposure", exposure);
        _tonemap.Set("uMode", shaderMode);
        _tonemap.Set("uHdr", 0);
        _tonemap.Set("uBackdrop", 1);
        GL.ActiveTexture(TextureUnit.Texture1);
        GL.BindTexture(TextureTarget.Texture2D, _backdrop);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, source);
        GL.BindVertexArray(_emptyVao);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
        GL.BindTexture(TextureTarget.Texture2D, 0);
    }

    // ---- Geometry ----

    private int CreateQuadVao()
    {
        // corner xyz, normal, uv, colour
        float[] vertices =
        [
            -0.5f, -0.5f, 0, 0, 0, 1, 0, 1, 1, 1, 1, 1,
             0.5f, -0.5f, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1,
             0.5f,  0.5f, 0, 0, 0, 1, 1, 0, 1, 1, 1, 1,
            -0.5f,  0.5f, 0, 0, 0, 1, 0, 0, 1, 1, 1, 1,
        ];
        uint[] indices = [0, 1, 2, 0, 2, 3];
        return CreateVao(vertices, indices);
    }

    private (int Vao, int IndexCount)? TryGetMeshVao(PrimitiveEntry primitive)
    {
        if (_meshVaos.TryGetValue(primitive, out var cached))
            return cached;
        PrimitiveMesh mesh;
        try { mesh = primitive.GetMesh(); }
        catch (Exception) { return null; }

        var vertices = new float[mesh.Positions.Length * 12];
        for (int i = 0; i < mesh.Positions.Length; i++)
        {
            int o = i * 12;
            var p = mesh.Positions[i]; var n = mesh.Normals[i]; var uv = mesh.TexCoords[i]; var c = mesh.Colors[i];
            vertices[o] = p.X; vertices[o + 1] = p.Y; vertices[o + 2] = p.Z;
            vertices[o + 3] = n.X; vertices[o + 4] = n.Y; vertices[o + 5] = n.Z;
            vertices[o + 6] = uv.X; vertices[o + 7] = uv.Y;
            vertices[o + 8] = c.X; vertices[o + 9] = c.Y; vertices[o + 10] = c.Z; vertices[o + 11] = c.W;
        }
        var entry = (CreateVao(vertices, mesh.Indices), mesh.Indices.Length);
        _meshVaos[primitive] = entry;
        return entry;
    }

    private int CreateVao(float[] vertices, uint[] indices)
    {
        int vao = GL.GenVertexArray();
        GL.BindVertexArray(vao);
        int vbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.StaticDraw);
        int ebo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, ebo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, indices.Length * sizeof(uint), indices, BufferUsageHint.StaticDraw);
        const int stride = 12 * sizeof(float);
        GL.EnableVertexAttribArray(0); GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, 0);
        GL.EnableVertexAttribArray(1); GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, 3 * sizeof(float));
        GL.EnableVertexAttribArray(2); GL.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, 6 * sizeof(float));
        GL.EnableVertexAttribArray(3); GL.VertexAttribPointer(3, 4, VertexAttribPointerType.Float, false, stride, 8 * sizeof(float));

        // Per-instance attributes 4..13 from the shared instance buffer.
        GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVbo);
        const int instanceStride = EmitterBatch.FloatsPerInstance * sizeof(float);
        for (int i = 0; i < 10; i++)
        {
            GL.EnableVertexAttribArray(4 + i);
            GL.VertexAttribPointer(4 + i, 4, VertexAttribPointerType.Float, false, instanceStride, i * 4 * sizeof(float));
            GL.VertexAttribDivisor(4 + i, 1);
        }
        GL.BindVertexArray(0);
        return vao;
    }

    // ---- Targets ----

    private void EnsureTargets(int width, int height)
    {
        if (_hdrFbo != 0 && width == _width && height == _height)
            return;
        DeleteTargets();
        _width = width;
        _height = height;

        _hdrColor = CreateColorTexture(PixelInternalFormat.Rgba16f, PixelType.HalfFloat);
        // A depth texture rather than a renderbuffer, so scene depth can be linearised for the particle shaders.
        _depthTexture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _depthTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Depth24Stencil8, width, height, 0, PixelFormat.DepthStencil, PixelType.UnsignedInt248, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        _hdrFbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _hdrFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _hdrColor, 0);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, TextureTarget.Texture2D, _depthTexture, 0);
        _gbufNormal = CreateColorTexture(PixelInternalFormat.Rgba16f, PixelType.HalfFloat);
        _gbufBase = CreateColorTexture(PixelInternalFormat.Rgba8, PixelType.UnsignedByte);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment1, TextureTarget.Texture2D, _gbufNormal, 0);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment3, TextureTarget.Texture2D, _gbufBase, 0);
        Check("HDR");

        _linearDepth = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _linearDepth);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.R32f, width, height, 0, PixelFormat.Red, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        _linearDepthUpright = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _linearDepthUpright);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.R32f, width, height, 0, PixelFormat.Red, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        _linearFbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _linearFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _linearDepth, 0);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment1, TextureTarget.Texture2D, _linearDepthUpright, 0);
        Check("linear depth");

        _ldrColor = CreateColorTexture(PixelInternalFormat.Rgba8, PixelType.UnsignedByte);
        _ldrFbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _ldrFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _ldrColor, 0);
        Check("LDR");
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);

        _backdrop = CreateColorTexture(PixelInternalFormat.Rgba16f, PixelType.HalfFloat);
        _backdropFbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _backdropFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _backdrop, 0);
        Check("backdrop");

        _composeColor = CreateColorTexture(PixelInternalFormat.Rgba16f, PixelType.HalfFloat);
        _composeFbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _composeFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _composeColor, 0);
        Check("compose");
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);

        _targets.Width = width;
        _targets.Height = height;
        _targets.Framebuffer = _hdrFbo;
        _targets.LightBuffer = _hdrColor;
        _targets.WorldNormal = _gbufNormal;
        _targets.BaseColor = _gbufBase;
        _targets.DepthStencil = _depthTexture;
        _targets.LinearDepth = _linearDepthUpright;
    }

    private int CreateColorTexture(PixelInternalFormat format, PixelType type)
    {
        int tex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, tex);
        GL.TexImage2D(TextureTarget.Texture2D, 0, format, _width, _height, 0, PixelFormat.Rgba, type, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        return tex;
    }

    private static void Check(string name)
    {
        var status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != FramebufferErrorCode.FramebufferComplete)
            throw new InvalidOperationException($"{name} framebuffer incomplete: {status}");
    }

    private void DeleteTargets()
    {
        if (_hdrFbo != 0) GL.DeleteFramebuffer(_hdrFbo);
        if (_ldrFbo != 0) GL.DeleteFramebuffer(_ldrFbo);
        if (_hdrColor != 0) GL.DeleteTexture(_hdrColor);
        if (_ldrColor != 0) GL.DeleteTexture(_ldrColor);
        if (_depthTexture != 0) GL.DeleteTexture(_depthTexture);
        if (_linearDepth != 0) GL.DeleteTexture(_linearDepth);
        if (_linearFbo != 0) GL.DeleteFramebuffer(_linearFbo);
        if (_linearDepthUpright != 0) GL.DeleteTexture(_linearDepthUpright);
        if (_gbufNormal != 0) GL.DeleteTexture(_gbufNormal);
        if (_gbufBase != 0) GL.DeleteTexture(_gbufBase);
        if (_composeColor != 0) GL.DeleteTexture(_composeColor);
        if (_composeFbo != 0) GL.DeleteFramebuffer(_composeFbo);
        if (_backdrop != 0) GL.DeleteTexture(_backdrop);
        if (_backdropFbo != 0) GL.DeleteFramebuffer(_backdropFbo);
        _hdrFbo = _ldrFbo = _hdrColor = _ldrColor = _depthTexture = _linearDepth = _linearFbo = _gbufNormal = _gbufBase = _composeColor = _composeFbo = _linearDepthUpright = _backdrop = _backdropFbo = 0;
    }

    public void Dispose()
    {
        _gamePass.Dispose();
        Environment.Dispose();
        _gameShaders.Dispose();
        DeleteTargets();
        foreach (var sampler in _samplers.Values) GL.DeleteSampler(sampler);
        foreach (var mesh in _meshVaos.Values) GL.DeleteVertexArray(mesh.Vao);
        GL.DeleteVertexArray(_quadVao);
        GL.DeleteVertexArray(_emptyVao);
        if (_gridVao != 0) { GL.DeleteVertexArray(_gridVao); GL.DeleteBuffer(_gridVbo); }
        GL.DeleteBuffer(_instanceVbo);
        GL.DeleteTexture(_whiteTexture);
        _particles.Dispose();
        _background.Dispose();
        _tonemap.Dispose();
        _linearize.Dispose();
        _lines.Dispose();
    }
}
