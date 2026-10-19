using System.Numerics;
using System.Runtime.InteropServices;
using OdysseyParticleStudio.Models;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// Draws skinned BFRES models with simple lighting: albedo, a key light, sky/ground ambient and a soft rim. It is a
/// stand-in for SMO's deferred material shaders, good enough to place effects in context. Meshes are uploaded once
/// per model; the bone palette goes to a storage buffer each draw.
/// </summary>
public sealed class ModelRenderer : IDisposable
{
    private const int BonePaletteBinding = 7;

    private const string VertexSource = """
        #version 430 core
        layout (location = 0) in vec3 aPosition;
        layout (location = 1) in vec3 aNormal;
        layout (location = 2) in vec2 aUv;
        layout (location = 3) in vec4 aWeights;
        layout (location = 4) in ivec4 aBones;
        layout (std430, binding = 7) readonly buffer BonePalette { mat4 uBones[]; };
        uniform mat4 uWorld;
        uniform mat4 uViewProj;
        out vec3 vNormal;
        out vec3 vPosition;
        out vec2 vUv;
        void main()
        {
            mat4 skin = uBones[aBones.x] * aWeights.x + uBones[aBones.y] * aWeights.y
                      + uBones[aBones.z] * aWeights.z + uBones[aBones.w] * aWeights.w;
            mat4 world = uWorld * skin;
            vec4 position = world * vec4(aPosition, 1.0);
            vNormal = mat3(world) * aNormal;
            vPosition = position.xyz;
            vUv = aUv;
            gl_Position = uViewProj * position;
        }
        """;

    private const string FragmentSource = """
        #version 430 core
        in vec3 vNormal;
        in vec3 vPosition;
        in vec2 vUv;
        uniform sampler2D uAlbedo;
        uniform int uHasAlbedo;
        uniform vec3 uCameraPosition;
        uniform vec3 uLightDirection;
        uniform vec3 uTint;
        layout (location = 0) out vec4 oColor;
        void main()
        {
            vec4 albedo = uHasAlbedo != 0 ? texture(uAlbedo, vUv) : vec4(0.75, 0.75, 0.75, 1.0);
            if (albedo.a < 0.5)
                discard;
            vec3 n = normalize(vNormal);
            if (!gl_FrontFacing)
                n = -n;
            vec3 toLight = -normalize(uLightDirection);
            float diffuse = max(dot(n, toLight), 0.0);
            vec3 ambient = mix(vec3(0.20, 0.18, 0.16), vec3(0.50, 0.57, 0.70), n.y * 0.5 + 0.5);
            vec3 toEye = normalize(uCameraPosition - vPosition);
            float rim = pow(1.0 - max(dot(n, toEye), 0.0), 3.0) * 0.2;
            vec3 color = albedo.rgb * uTint * (ambient + vec3(1.0, 0.97, 0.92) * diffuse * 1.15) + rim;
            oColor = vec4(color, 1.0);
        }
        """;

    private sealed class GpuMesh
    {
        public required int Vao, Vertices, Bones, Indices, IndexCount, MaterialIndex, Bone;
    }

    private readonly GLProgram _program = new(VertexSource, FragmentSource);
    private readonly Dictionary<ModelData, List<GpuMesh>> _meshes = new(ReferenceEqualityComparer.Instance);
    private readonly int _palette = GL.GenBuffer();
    private readonly int _sampler;

    public ModelRenderer()
    {
        _sampler = GL.GenSampler();
        GL.SamplerParameter(_sampler, SamplerParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        GL.SamplerParameter(_sampler, SamplerParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        GL.SamplerParameter(_sampler, SamplerParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.SamplerParameter(_sampler, SamplerParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
    }

    /// <param name="skinning">Per-bone skinning matrices (<see cref="Pose.Skinning"/>).</param>
    /// <param name="world">Model placement.</param>
    /// <param name="isMeshVisible">Bone visibility (shapes are hidden with the bone they're bound to).</param>
    public void Draw(ModelData model, Matrix4x4[] skinning, Matrix4x4 world, Func<MeshData, bool> isMeshVisible,
        ParticleCamera camera, TextureCache textures, Vector3 tint)
    {
        var meshes = GetMeshes(model);
        _program.Use();
        _program.SetMatrix("uWorld", world);
        _program.SetMatrix("uViewProj", camera.ViewProjection);
        _program.Set("uCameraPosition", camera.Position);
        _program.Set("uLightDirection", Vector3.Normalize(new Vector3(-0.4f, -0.8f, -0.45f)));
        _program.Set("uTint", tint);
        _program.Set("uAlbedo", 0);

        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _palette);
        var span = MemoryMarshal.Cast<Matrix4x4, byte>(skinning.AsSpan());
        GL.BufferData(BufferTarget.ShaderStorageBuffer, span.Length, ref MemoryMarshal.GetReference(span), BufferUsageHint.StreamDraw);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, BonePaletteBinding, _palette);

        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Lequal);
        GL.DepthMask(true);
        GL.Disable(EnableCap.Blend);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindSampler(0, _sampler);

        for (int i = 0; i < meshes.Count; i++)
        {
            var mesh = meshes[i];
            if (!isMeshVisible(model.Meshes[i]))
                continue;
            var material = mesh.MaterialIndex < model.Materials.Count ? model.Materials[mesh.MaterialIndex] : null;
            var albedo = material?.Albedo != null ? textures.Get(material.Albedo, thumbnail: false) : null;
            GL.BindTexture(TextureTarget.Texture2D, albedo?.Handle ?? 0);
            _program.Set("uHasAlbedo", albedo != null ? 1 : 0);

            switch (material?.Culling ?? FaceCulling.Back)
            {
                case FaceCulling.None: GL.Disable(EnableCap.CullFace); break;
                case FaceCulling.Front: GL.Enable(EnableCap.CullFace); GL.CullFace(CullFaceMode.Front); break;
                default: GL.Enable(EnableCap.CullFace); GL.CullFace(CullFaceMode.Back); break;
            }

            GL.BindVertexArray(mesh.Vao);
            GL.DrawElements(PrimitiveType.Triangles, mesh.IndexCount, DrawElementsType.UnsignedInt, 0);
        }

        GL.BindVertexArray(0);
        GL.BindSampler(0, 0);
        GL.Disable(EnableCap.CullFace);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, BonePaletteBinding, 0);
    }

    private List<GpuMesh> GetMeshes(ModelData model)
    {
        if (_meshes.TryGetValue(model, out var meshes))
            return meshes;
        meshes = model.Meshes.Select(Upload).ToList();
        _meshes[model] = meshes;
        return meshes;
    }

    private static GpuMesh Upload(MeshData mesh)
    {
        int count = mesh.Positions.Length;
        // Interleaved: position (3), normal (3), uv (2), weights (4).
        var vertices = new float[count * 12];
        for (int v = 0; v < count; v++)
        {
            int o = v * 12;
            var p = mesh.Positions[v];
            var n = mesh.Normals[v];
            var uv = mesh.TexCoords[v];
            vertices[o] = p.X; vertices[o + 1] = p.Y; vertices[o + 2] = p.Z;
            vertices[o + 3] = n.X; vertices[o + 4] = n.Y; vertices[o + 5] = n.Z;
            vertices[o + 6] = uv.X; vertices[o + 7] = uv.Y;
            for (int k = 0; k < 4; k++)
                vertices[o + 8 + k] = mesh.BoneWeights[v * 4 + k];
        }

        int vao = GL.GenVertexArray();
        GL.BindVertexArray(vao);

        int vbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.StaticDraw);
        const int stride = 12 * sizeof(float);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, 3 * sizeof(float));
        GL.EnableVertexAttribArray(2);
        GL.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, 6 * sizeof(float));
        GL.EnableVertexAttribArray(3);
        GL.VertexAttribPointer(3, 4, VertexAttribPointerType.Float, false, stride, 8 * sizeof(float));

        int bones = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, bones);
        GL.BufferData(BufferTarget.ArrayBuffer, mesh.BoneIndices.Length * sizeof(int), mesh.BoneIndices, BufferUsageHint.StaticDraw);
        GL.EnableVertexAttribArray(4);
        GL.VertexAttribIPointer(4, 4, VertexAttribIntegerType.Int, 4 * sizeof(int), IntPtr.Zero);

        int ibo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, ibo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, mesh.Indices.Length * sizeof(uint), mesh.Indices, BufferUsageHint.StaticDraw);

        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        return new GpuMesh { Vao = vao, Vertices = vbo, Bones = bones, Indices = ibo, IndexCount = mesh.Indices.Length, MaterialIndex = mesh.MaterialIndex, Bone = mesh.Bone };
    }

    /// <summary>Frees the GPU copies of models no longer shown.</summary>
    public void Release(ModelData model)
    {
        if (!_meshes.Remove(model, out var meshes))
            return;
        foreach (var mesh in meshes)
        {
            GL.DeleteVertexArray(mesh.Vao);
            GL.DeleteBuffer(mesh.Vertices);
            GL.DeleteBuffer(mesh.Bones);
            GL.DeleteBuffer(mesh.Indices);
        }
    }

    public void Dispose()
    {
        foreach (var model in _meshes.Keys.ToList())
            Release(model);
        GL.DeleteBuffer(_palette);
        GL.DeleteSampler(_sampler);
        _program.Dispose();
    }
}
