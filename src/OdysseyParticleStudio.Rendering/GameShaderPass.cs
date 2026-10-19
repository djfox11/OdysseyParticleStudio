using System.Numerics;
using OdysseyParticleStudio.Sim;
using OdysseyParticleStudio.Vfx;
using OdysseyParticleStudio.Vfx.Shaders;
using OpenTK.Graphics.OpenGL;
using B = OdysseyParticleStudio.Vfx.Shaders.GameShaderBindings;

namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// Draws emitters with the game's own (translated) shaders: fills the uniform blocks, binds per-vertex and
/// per-instance attributes by reflection name, and provides the scene textures the shaders sample.
/// </summary>
internal sealed class GameShaderPass : IDisposable
{
    private const int VertexFloats = 16;   // position, normal, texcoord, colour (vec4 each)
    private const int InstanceFloats = 48; // 12 vec4 (see instance attribute map below)

    /// <summary>Per-instance attribute → vec4 slot in the instance buffer.</summary>
    private static readonly Dictionary<string, int> InstanceSlots = new()
    {
        ["sysLocalPosAttr"] = 0,
        ["sysLocalVecAttr"] = 1,
        ["sysLocalDiffAttr"] = 2,
        ["sysScaleAttr"] = 3,
        ["sysRandomAttr"] = 4,
        ["sysInitRotateAttr"] = 5,
        ["sysEmtMat0Attr"] = 6,
        ["sysEmtMat1Attr"] = 7,
        ["sysEmtMat2Attr"] = 8,
        ["sysEmitterPluginAttr0"] = 9,
        ["sysEmitterPluginAttr1"] = 10,
    };

    private static readonly Dictionary<string, int> VertexSlots = new()
    {
        ["sysPosAttr"] = 0,
        ["sysNormalAttr"] = 1,
        ["sysTexCoordAttr"] = 2,
        ["sysVertexColor0Attr"] = 3,
    };

    private readonly int[] _blocks = new int[B.BlockCount];
    private readonly int _instanceVbo = GL.GenBuffer();
    private readonly int _stripeVbo = GL.GenBuffer();
    private readonly Dictionary<GameShaderProgram, int> _stripeVaos = new();
    private readonly int _quadVbo;
    private readonly Dictionary<PrimitiveEntry, (int Vbo, int Ebo, int IndexCount)> _meshes = new();
    private readonly Dictionary<(GameShaderProgram, PrimitiveEntry?), int> _vaos = new();
    private readonly Dictionary<EmitterNode, (byte[] Static, byte[] Custom)> _emitterBlocks = new(ReferenceEqualityComparer.Instance);
    private readonly int _depthTexture;
    private readonly int _environment;
    private readonly bool _ownsEnvironment;
    private int _frameDepth;
    private readonly int _white;
    private int _frameCopy, _frameCopyWidth, _frameCopyHeight;
    private (int Read, int Draw) _copyFbos;

    /// <param name="environment">Cafe Shader Studio's environment cube, shared with the model materials; when it
    /// couldn't be loaded, a procedural sky stands in (with an identity HDR translation).</param>
    private bool _pluginInUse;

    public GameShaderPass(int whiteTexture, MaterialEnvironment environment)
    {
        _white = whiteTexture;
        for (int i = 0; i < _blocks.Length; i++)
        {
            _blocks[i] = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.UniformBuffer, _blocks[i]);
            GL.BufferData(BufferTarget.UniformBuffer, GameShaderCache.BlockSize, IntPtr.Zero, BufferUsageHint.DynamicDraw);
        }
        Upload(B.Custom1, GameUniforms.SceneDefaults());
        // The CSS cube encodes HDR in alpha (decoded as a^4 · 1024, as for the materials); the procedural sky doesn't.
        Upload(B.HdrTranslate, environment.Error == null ? Smo.Actors.MaterialUniforms.HdrTranslate() : GameUniforms.HdrTranslate());
        Clear(B.Custom2);
        Clear(B.EmitterPlugin);
        Clear(B.Unknown);
        GL.BindBuffer(BufferTarget.UniformBuffer, 0);

        // Quad as a 4-vertex strip in gl_VertexID order: bit 0 = +x, bit 1 = +y (as the game's shaders assume).
        float[] quad =
        [
            -0.5f, -0.5f, 0, 1,  0, 0, 1, 0,  0, 1, 0, 1,  1, 1, 1, 1,
             0.5f, -0.5f, 0, 1,  0, 0, 1, 0,  1, 1, 1, 1,  1, 1, 1, 1,
            -0.5f,  0.5f, 0, 1,  0, 0, 1, 0,  0, 0, 0, 0,  1, 1, 1, 1,
             0.5f,  0.5f, 0, 1,  0, 0, 1, 0,  1, 0, 1, 0,  1, 1, 1, 1,
        ];
        _quadVbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _quadVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, quad.Length * sizeof(float), quad, BufferUsageHint.StaticDraw);

        // Normalized linear scene depth: the preview has no opaque geometry, so everything is at the far plane.
        _depthTexture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _depthTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.R32f, 1, 1, 0, PixelFormat.Red, PixelType.Float, new[] { 1f });
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _ownsEnvironment = environment.Error != null;
        _environment = _ownsEnvironment ? CreateEnvironmentCube() : environment.Cube;
    }

    /// <summary>Per-frame blocks: view and support buffer.</summary>
    /// <param name="linearDepth">Normalized linear scene depth (when scene geometry was drawn), or 0 for "far everywhere".</param>
    public void BeginFrame(ParticleCamera camera, int width, int height, int hdrColor, int linearDepth = 0, SceneLighting? scene = null)
    {
        Upload(B.Custom1, GameUniforms.Scene(camera.View, scene));
        _frameDepth = linearDepth != 0 ? linearDepth : _depthTexture;
        Upload(B.View, GameUniforms.View(camera.View, camera.Projection, camera.Position, camera.Right, camera.Up, camera.Forward,
            camera.Near, camera.Far, width, height));
        Upload(B.SupportBuffer, GameUniforms.SupportBuffer(width, height));
        CopyFrame(hdrColor, width, height);
    }

    public void Draw(EmitterBatch batch, GameShaderProgram program, float frame)
    {
        BindEmitter(batch, program, frame);
        UploadInstances(batch);
        var mesh = batch.Mesh;
        int vao = GetVao(program, mesh);
        GL.UseProgram(program.Handle);
        GL.BindVertexArray(vao);
        SetConstantAttributes(program);
        if (mesh != null && _meshes.TryGetValue(mesh, out var m))
            GL.DrawElementsInstanced(PrimitiveType.Triangles, m.IndexCount, DrawElementsType.UnsignedInt, IntPtr.Zero, batch.Count);
        else
            GL.DrawArraysInstanced(PrimitiveType.TriangleStrip, 0, 4, batch.Count);
        GL.BindVertexArray(0);
    }

    /// <summary>Draws a stripe emitter's ribbons, one draw per stripe (each has its own plugin block).</summary>
    public void DrawStripes(EmitterBatch batch, GameShaderProgram program, float frame)
    {
        BindEmitter(batch, program, frame);
        var settings = batch.Definition.Stripe!;
        int vao = GetStripeVao(program);
        // Ribbons face whichever way their history bends; draw both sides.
        GL.Disable(EnableCap.CullFace);
        GL.UseProgram(program.Handle);
        GL.BindVertexArray(vao);
        foreach (var stripe in batch.Stripes!)
        {
            var head = stripe.Head;
            var colors = ParticleAppearance.Evaluate(batch.Definition, head.Age, head.Life, head.Random);
            Upload(B.EmitterPlugin, GameUniforms.StripePlugin(settings, stripe, colors.Color0, colors.Color1));
            _pluginInUse = true;

            var data = new float[stripe.Vertices.Length * 16];
            for (int i = 0; i < stripe.Vertices.Length; i++)
            {
                var v = stripe.Vertices[i];
                int o = i * 16;
                void Put(Vector4 a) { data[o] = a.X; data[o + 1] = a.Y; data[o + 2] = a.Z; data[o + 3] = a.W; o += 4; }
                Put(v.Attr0); Put(v.Attr1); Put(v.Attr2); Put(v.Attr3);
            }
            GL.BindBuffer(BufferTarget.ArrayBuffer, _stripeVbo);
            GL.BufferData(BufferTarget.ArrayBuffer, data.Length * sizeof(float), data, BufferUsageHint.StreamDraw);
            GL.DrawArrays(PrimitiveType.Triangles, 0, stripe.Vertices.Length);
        }
        GL.BindVertexArray(0);
    }

    private int GetStripeVao(GameShaderProgram program)
    {
        if (_stripeVaos.TryGetValue(program, out int vao))
            return vao;
        vao = GL.GenVertexArray();
        GL.BindVertexArray(vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _stripeVbo);
        foreach (var (name, location) in program.Inputs)
        {
            if (!name.StartsWith("sysEmitterPluginAttr", StringComparison.Ordinal) || !int.TryParse(name.AsSpan("sysEmitterPluginAttr".Length), out int slot) || slot > 3)
            {
                GL.DisableVertexAttribArray(location);
                continue;
            }
            GL.EnableVertexAttribArray(location);
            GL.VertexAttribPointer(location, 4, VertexAttribPointerType.Float, false, 16 * sizeof(float), slot * 4 * sizeof(float));
            GL.VertexAttribDivisor(location, 0);
        }
        GL.BindVertexArray(0);
        _stripeVaos[program] = vao;
        return vao;
    }

    /// <summary>The blocks and scene textures every draw of an emitter uses.</summary>
    private void BindEmitter(EmitterBatch batch, GameShaderProgram program, float frame)
    {
        var node = batch.Definition.Node;
        if (!_emitterBlocks.TryGetValue(node, out var blocks))
        {
            blocks = (GameUniforms.EmitterStatic(node), GameUniforms.CustomShaderParameters(node));
            _emitterBlocks[node] = blocks;
        }
        Upload(B.EmitterStatic, blocks.Static);
        Upload(B.CustomReserved, blocks.Custom);
        Upload(B.EmitterDynamic, GameUniforms.EmitterDynamic(batch.State, frame));
        if (batch.Definition.AreaLoop is { } loop)
            Upload(B.EmitterPlugin, GameUniforms.AreaLoopPlugin(loop, loop.Center(batch.State.Transform)));
        else if (_pluginInUse)
            Clear(B.EmitterPlugin);
        _pluginInUse = batch.Definition.AreaLoop != null;

        for (int i = 0; i < B.BlockCount; i++)
        {
            int buffer = i == B.VertexConstants ? program.VertexConstantsBuffer
                       : i == B.FragmentConstants ? program.FragmentConstantsBuffer
                       : _blocks[i];
            GL.BindBufferRange(BufferRangeTarget.UniformBuffer, i, buffer, IntPtr.Zero, GameShaderCache.BlockSize);
        }

        BindTexture(B.DepthBuffer, TextureTarget.Texture2D, _frameDepth);
        BindTexture(B.FrameBuffer, TextureTarget.Texture2D, _frameCopy != 0 ? _frameCopy : _white);
        BindTexture(B.CustomTexture0, TextureTarget.Texture2D, _white);
        BindTexture(B.CustomCube0, TextureTarget.TextureCubeMap, _environment);
        BindTexture(B.Unknown2D, TextureTarget.Texture2D, _white);
        BindTexture(B.UnknownCube, TextureTarget.TextureCubeMap, _environment);
    }

    private void UploadInstances(EmitterBatch batch)
    {
        var def = batch.Definition;
        // Only GPU-vertex shaders integrate motion from the birth state; CPU and compute emitters read the current state.
        bool current = def.Calc != CalcMode.GpuVertex;
        var data = new float[batch.Count * InstanceFloats];
        for (int i = 0; i < batch.Count; i++)
        {
            var p = batch.Particles[i];
            var s = p.Spawn;
            int o = i * InstanceFloats;
            void Put(Vector4 v) { data[o] = v.X; data[o + 1] = v.Y; data[o + 2] = v.Z; data[o + 3] = v.W; o += 4; }
            float life = float.IsInfinity(s.Life) ? 1e7f : s.Life;
            Put(new Vector4(current ? p.LocalPosition : s.Position, life));
            Put(new Vector4(current ? p.LocalVelocity : s.Velocity, s.Birth));
            Put(Vector4.Zero);
            Put(new Vector4(s.Scale, s.Momentum));
            Put(s.Random);
            Put(new Vector4(s.InitRotation * def.RotateAxisMask, 0));
            var (r0, r1, r2) = GameUniforms.Rows(p.EmitterTransform);
            Put(r0);
            Put(r1);
            Put(r2);
        }
        GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, data.Length * sizeof(float), data, BufferUsageHint.StreamDraw);
    }

    private int GetVao(GameShaderProgram program, PrimitiveEntry? mesh)
    {
        if (_vaos.TryGetValue((program, mesh), out int vao))
            return vao;

        int vertexBuffer = _quadVbo;
        if (mesh != null && GetMesh(mesh) is { } m)
            vertexBuffer = m.Vbo;

        vao = GL.GenVertexArray();
        GL.BindVertexArray(vao);
        foreach (var (name, location) in program.Inputs)
        {
            if (VertexSlots.TryGetValue(name, out int vslot))
            {
                GL.BindBuffer(BufferTarget.ArrayBuffer, vertexBuffer);
                GL.EnableVertexAttribArray(location);
                GL.VertexAttribPointer(location, 4, VertexAttribPointerType.Float, false, VertexFloats * sizeof(float), vslot * 4 * sizeof(float));
                GL.VertexAttribDivisor(location, 0);
            }
            else if (InstanceSlots.TryGetValue(name, out int islot))
            {
                GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVbo);
                GL.EnableVertexAttribArray(location);
                GL.VertexAttribPointer(location, 4, VertexAttribPointerType.Float, false, InstanceFloats * sizeof(float), islot * 4 * sizeof(float));
                GL.VertexAttribDivisor(location, 1);
            }
        }
        if (mesh != null && _meshes.TryGetValue(mesh, out var meshBuffers))
            GL.BindBuffer(BufferTarget.ElementArrayBuffer, meshBuffers.Ebo);
        GL.BindVertexArray(0);
        _vaos[(program, mesh)] = vao;
        return vao;
    }

    /// <summary>Inputs we don't stream (tangents, unknown plugin data) get constant values; this is context state, not VAO state.</summary>
    private static void SetConstantAttributes(GameShaderProgram program)
    {
        foreach (var (name, location) in program.Inputs)
        {
            if (VertexSlots.ContainsKey(name) || InstanceSlots.ContainsKey(name))
                continue;
            if (name == "sysTangentAttr")
                GL.VertexAttrib4(location, 1f, 0f, 0f, 1f);
            else
                GL.VertexAttrib4(location, 0f, 0f, 0f, 0f);
        }
    }

    private (int Vbo, int Ebo, int IndexCount)? GetMesh(PrimitiveEntry primitive)
    {
        if (_meshes.TryGetValue(primitive, out var cached))
            return cached;
        PrimitiveMesh mesh;
        try { mesh = primitive.GetMesh(); }
        catch (Exception) { return null; }

        var vertices = new float[mesh.Positions.Length * VertexFloats];
        for (int i = 0; i < mesh.Positions.Length; i++)
        {
            int o = i * VertexFloats;
            var p = mesh.Positions[i]; var n = mesh.Normals[i]; var uv = mesh.TexCoords[i]; var c = mesh.Colors[i];
            vertices[o] = p.X; vertices[o + 1] = p.Y; vertices[o + 2] = p.Z; vertices[o + 3] = 1;
            vertices[o + 4] = n.X; vertices[o + 5] = n.Y; vertices[o + 6] = n.Z;
            vertices[o + 8] = uv.X; vertices[o + 9] = uv.Y; vertices[o + 10] = uv.X; vertices[o + 11] = uv.Y;
            vertices[o + 12] = c.X; vertices[o + 13] = c.Y; vertices[o + 14] = c.Z; vertices[o + 15] = c.W;
        }
        // Binding an element buffer modifies whichever VAO is bound; make sure none is.
        GL.BindVertexArray(0);
        int vbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.StaticDraw);
        int ebo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, ebo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, mesh.Indices.Length * sizeof(uint), mesh.Indices, BufferUsageHint.StaticDraw);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, 0);
        var entry = (vbo, ebo, mesh.Indices.Length);
        _meshes[primitive] = entry;
        return entry;
    }

    private void CopyFrame(int hdrColor, int width, int height)
    {
        if (_frameCopy == 0 || width != _frameCopyWidth || height != _frameCopyHeight)
        {
            if (_frameCopy != 0) GL.DeleteTexture(_frameCopy);
            _frameCopy = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, _frameCopy);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba16f, width, height, 0, PixelFormat.Rgba, PixelType.HalfFloat, IntPtr.Zero);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.BindTexture(TextureTarget.Texture2D, 0);
            (_frameCopyWidth, _frameCopyHeight) = (width, height);
        }
        // Scene colour behind the particles, for distortion shaders. Copied upside down, like the linear depth: the game
        // shaders compute screen UVs with the origin at the top left.
        if (_copyFbos == default)
            _copyFbos = (GL.GenFramebuffer(), GL.GenFramebuffer());
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _copyFbos.Read);
        GL.FramebufferTexture2D(FramebufferTarget.ReadFramebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, hdrColor, 0);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _copyFbos.Draw);
        GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _frameCopy, 0);
        GL.BlitFramebuffer(0, 0, width, height, 0, height, width, 0, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    /// <summary>A procedural sky (bright zenith, warm horizon, dark ground) with mips, standing in for the stage's environment map.</summary>
    private static int CreateEnvironmentCube()
    {
        const int size = 32;
        int tex = GL.GenTexture();
        GL.BindTexture(TextureTarget.TextureCubeMap, tex);
        var pixels = new float[size * size * 4];
        for (int face = 0; face < 6; face++)
        {
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size * 2 - 1, v = (y + 0.5f) / size * 2 - 1;
                    var dir = Vector3.Normalize(face switch
                    {
                        0 => new Vector3(1, -v, -u),
                        1 => new Vector3(-1, -v, u),
                        2 => new Vector3(u, 1, v),
                        3 => new Vector3(u, -1, -v),
                        4 => new Vector3(u, -v, 1),
                        _ => new Vector3(-u, -v, -1),
                    });
                    var zenith = new Vector3(0.45f, 0.65f, 1.0f);
                    var horizon = new Vector3(1.0f, 0.92f, 0.8f);
                    var ground = new Vector3(0.18f, 0.16f, 0.14f);
                    var c = dir.Y >= 0 ? Vector3.Lerp(horizon, zenith, MathF.Pow(dir.Y, 0.6f)) : Vector3.Lerp(horizon * 0.5f, ground, MathF.Min(1, -dir.Y * 3));
                    int o = (y * size + x) * 4;
                    pixels[o] = c.X; pixels[o + 1] = c.Y; pixels[o + 2] = c.Z; pixels[o + 3] = 1;
                }
            }
            GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, PixelInternalFormat.Rgba16f, size, size, 0, PixelFormat.Rgba, PixelType.Float, pixels);
        }
        GL.GenerateMipmap(GenerateMipmapTarget.TextureCubeMap);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapR, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        return tex;
    }

    private static void BindTexture(int unit, TextureTarget target, int texture)
    {
        GL.ActiveTexture(TextureUnit.Texture0 + unit);
        GL.BindTexture(target, texture);
        GL.BindSampler(unit, 0);
    }

    private void Upload(int block, float[] data)
    {
        GL.BindBuffer(BufferTarget.UniformBuffer, _blocks[block]);
        GL.BufferSubData(BufferTarget.UniformBuffer, IntPtr.Zero, data.Length * sizeof(float), data);
    }

    private void Upload(int block, byte[] data)
    {
        GL.BindBuffer(BufferTarget.UniformBuffer, _blocks[block]);
        if (data.Length > 0)
            GL.BufferSubData(BufferTarget.UniformBuffer, IntPtr.Zero, Math.Min(data.Length, GameShaderCache.BlockSize), data);
    }

    private void Clear(int block) => Upload(block, new byte[GameShaderCache.BlockSize]);

    /// <summary>Forgets per-emitter cached blocks (when a different effect is shown).</summary>
    public void ResetEmitterCache() => _emitterBlocks.Clear();

    public void Dispose()
    {
        foreach (var b in _blocks) GL.DeleteBuffer(b);
        foreach (var vao in _vaos.Values) GL.DeleteVertexArray(vao);
        foreach (var vao in _stripeVaos.Values) GL.DeleteVertexArray(vao);
        GL.DeleteBuffer(_stripeVbo);
        foreach (var m in _meshes.Values) { GL.DeleteBuffer(m.Vbo); GL.DeleteBuffer(m.Ebo); }
        GL.DeleteBuffer(_instanceVbo);
        GL.DeleteBuffer(_quadVbo);
        GL.DeleteTexture(_depthTexture);
        if (_ownsEnvironment)
            GL.DeleteTexture(_environment);
        if (_frameCopy != 0) GL.DeleteTexture(_frameCopy);
        if (_copyFbos != default) { GL.DeleteFramebuffer(_copyFbos.Read); GL.DeleteFramebuffer(_copyFbos.Draw); }
    }
}
