using System.Numerics;
using OdysseyParticleStudio.Vfx;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>Orbit-camera state for a preview viewport.</summary>
public sealed class OrbitCamera
{
    public float Yaw = MathF.PI * 0.25f;
    public float Pitch = 0.45f;
    public float DistanceScale = 2.4f;

    public void Orbit(Vector2 deltaPixels)
    {
        Yaw -= deltaPixels.X * 0.01f;
        Pitch = Math.Clamp(Pitch + deltaPixels.Y * 0.01f, -1.5f, 1.5f);
    }

    public void Zoom(float wheel) => DistanceScale = Math.Clamp(DistanceScale * MathF.Pow(0.88f, wheel), 0.4f, 20f);
}

/// <summary>Renders a primitive mesh into an offscreen framebuffer that ImGui can display.</summary>
public sealed class PrimitivePreview : IDisposable
{
    private const string VertexSource = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        uniform mat4 uMvp;
        out vec3 vNormal;
        out vec2 vUv;
        void main() {
            vNormal = aNormal;
            vUv = aUv;
            gl_Position = uMvp * vec4(aPos, 1.0);
        }
        """;

    private const string FragmentSource = """
        #version 330 core
        in vec3 vNormal;
        in vec2 vUv;
        uniform vec3 uLightDir;
        uniform vec4 uColor;
        uniform int uMode; // 0 = lit, 1 = flat colour (wireframe), 2 = UV checker
        out vec4 oColor;
        void main() {
            if (uMode == 1) { oColor = uColor; return; }
            vec3 n = normalize(vNormal);
            float diffuse = abs(dot(n, normalize(uLightDir)));
            float hemi = 0.5 + 0.5 * n.y;
            vec3 base = uColor.rgb;
            if (uMode == 2) {
                float c = mod(floor(vUv.x * 8.0) + floor(vUv.y * 8.0), 2.0);
                base = mix(vec3(0.85, 0.32, 0.34), vec3(0.95, 0.75, 0.30), c);
            }
            oColor = vec4(base * (0.25 + 0.15 * hemi + 0.7 * diffuse), 1.0);
        }
        """;

    private sealed class MeshBuffers(int vao, int vbo, int ebo, int indexCount, PrimitiveMesh mesh)
    {
        public readonly int Vao = vao, Vbo = vbo, Ebo = ebo, IndexCount = indexCount;
        public readonly PrimitiveMesh Mesh = mesh;
    }

    private readonly GLProgram _program = new(VertexSource, FragmentSource);
    private readonly Dictionary<PrimitiveEntry, MeshBuffers> _meshes = new();
    private int _fbo, _colorTex, _depthRb, _width, _height;

    public int ColorTexture => _colorTex;

    public void Render(PrimitiveEntry primitive, int width, int height, OrbitCamera camera, bool wireframe, bool uvChecker)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        EnsureTarget(width, height);
        var mesh = GetBuffers(primitive);

        // The caller restores the window viewport before ImGui renders.
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        GL.Viewport(0, 0, width, height);
        GL.ClearColor(0.075f, 0.082f, 0.10f, 1f);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.ScissorTest);

        float radius = MathF.Max(mesh.Mesh.Radius, 0.001f);
        float distance = radius * camera.DistanceScale;
        var eyeDir = new Vector3(MathF.Cos(camera.Pitch) * MathF.Sin(camera.Yaw), MathF.Sin(camera.Pitch), MathF.Cos(camera.Pitch) * MathF.Cos(camera.Yaw));
        var center = mesh.Mesh.Center;
        var view = Matrix4x4.CreateLookAt(center + eyeDir * distance, center, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4, width / (float)height, distance * 0.01f, distance * 10f);

        _program.Use();
        _program.SetMatrix("uMvp", view * proj);
        _program.Set("uLightDir", eyeDir + new Vector3(0.3f, 0.6f, 0.1f));
        GL.BindVertexArray(mesh.Vao);

        _program.Set("uMode", uvChecker ? 2 : 0);
        _program.Set("uColor", new Vector4(0.78f, 0.80f, 0.85f, 1f));
        GL.Enable(EnableCap.PolygonOffsetFill);
        GL.PolygonOffset(1f, 1f);
        GL.DrawElements(PrimitiveType.Triangles, mesh.IndexCount, DrawElementsType.UnsignedInt, 0);
        GL.Disable(EnableCap.PolygonOffsetFill);

        if (wireframe)
        {
            _program.Set("uMode", 1);
            _program.Set("uColor", new Vector4(0.90f, 0.28f, 0.30f, 1f));
            GL.PolygonMode(MaterialFace.FrontAndBack, PolygonMode.Line);
            GL.DrawElements(PrimitiveType.Triangles, mesh.IndexCount, DrawElementsType.UnsignedInt, 0);
            GL.PolygonMode(MaterialFace.FrontAndBack, PolygonMode.Fill);
        }

        GL.BindVertexArray(0);
        GL.Disable(EnableCap.DepthTest);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    private MeshBuffers GetBuffers(PrimitiveEntry primitive)
    {
        if (_meshes.TryGetValue(primitive, out var buffers))
            return buffers;

        var mesh = primitive.GetMesh();
        var interleaved = new float[mesh.Positions.Length * 8];
        for (int i = 0; i < mesh.Positions.Length; i++)
        {
            var p = mesh.Positions[i];
            var n = mesh.Normals[i];
            var uv = mesh.TexCoords[i];
            int o = i * 8;
            interleaved[o] = p.X; interleaved[o + 1] = p.Y; interleaved[o + 2] = p.Z;
            interleaved[o + 3] = n.X; interleaved[o + 4] = n.Y; interleaved[o + 5] = n.Z;
            interleaved[o + 6] = uv.X; interleaved[o + 7] = uv.Y;
        }

        int vao = GL.GenVertexArray();
        int vbo = GL.GenBuffer();
        int ebo = GL.GenBuffer();
        GL.BindVertexArray(vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, interleaved.Length * sizeof(float), interleaved, BufferUsageHint.StaticDraw);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, ebo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, mesh.Indices.Length * sizeof(uint), mesh.Indices, BufferUsageHint.StaticDraw);
        const int stride = 8 * sizeof(float);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, 3 * sizeof(float));
        GL.EnableVertexAttribArray(2);
        GL.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, 6 * sizeof(float));
        GL.BindVertexArray(0);

        buffers = new MeshBuffers(vao, vbo, ebo, mesh.Indices.Length, mesh);
        _meshes[primitive] = buffers;
        return buffers;
    }

    private void EnsureTarget(int width, int height)
    {
        if (_fbo != 0 && width == _width && height == _height)
            return;
        DeleteTarget();
        _width = width;
        _height = height;

        _colorTex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _colorTex);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, width, height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _depthRb = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthRb);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth24Stencil8, width, height);

        _fbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _colorTex, 0);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, _depthRb);
        var status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        if (status != FramebufferErrorCode.FramebufferComplete)
            throw new InvalidOperationException($"Preview framebuffer incomplete: {status}");
    }

    private void DeleteTarget()
    {
        if (_fbo != 0) GL.DeleteFramebuffer(_fbo);
        if (_colorTex != 0) GL.DeleteTexture(_colorTex);
        if (_depthRb != 0) GL.DeleteRenderbuffer(_depthRb);
        _fbo = _colorTex = _depthRb = 0;
    }

    public void Dispose()
    {
        DeleteTarget();
        foreach (var m in _meshes.Values)
        {
            GL.DeleteVertexArray(m.Vao);
            GL.DeleteBuffer(m.Vbo);
            GL.DeleteBuffer(m.Ebo);
        }
        _meshes.Clear();
        _program.Dispose();
    }
}
