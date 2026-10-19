using System.Numerics;
using System.Runtime.InteropServices;
using BfresLibrary;
using BfresLibrary.GX2;
using BfresLibrary.Helpers;
using OdysseyParticleStudio.Models;
using OdysseyParticleStudio.Sim;
using OdysseyParticleStudio.Smo.Actors;
using OdysseyParticleStudio.Vfx.Shaders;
using OpenTK.Graphics.OpenGL;
using B = OdysseyParticleStudio.Vfx.Shaders.MaterialShaderBindings;

namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// Draws BFRES models with SMO's own material shaders (alRenderMaterial), fed as Cafe Shader Studio feeds them: the
/// translated program for each material's options, the raw vertex buffers at the BFSHA attribute locations, the
/// material/skeleton/shape/view blocks, and CSS's environment cube and directional light. Meshes whose program isn't
/// ready (or failed) are left to the caller's fallback renderer.
/// </summary>
public enum MaterialPass { Opaque, Translucent }

public sealed class MaterialRenderer : IDisposable
{
    private sealed class GpuMesh
    {
        public required int Vao, IndexBuffer, IndexCount;
        public required int[] Buffers;
        public required HashSet<int> Locations;
    }

    private readonly GameShaderCache _shaders;
    private readonly MaterialEnvironment _environment;
    private readonly int[] _blocks = new int[B.BlockCount];
    private readonly Dictionary<MeshData, GpuMesh> _meshes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<MeshData, MaterialProgram?> _programs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Material, byte[]> _materialBlocks = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(GX2TexClamp, GX2TexClamp), int> _samplers = new();
    private readonly Dictionary<ModelData, Dictionary<string, TextureEntryRef>> _textures = new(ReferenceEqualityComparer.Instance);
    private readonly int _materialBlock;
    private GameLighting? _lighting;

    private sealed record TextureEntryRef(Vfx.TextureEntry? Entry);

    /// <summary>Draw every face regardless of display_face (cube captures through mirrored face cameras).</summary>
    public bool DoubleSided { get; set; }

    /// <summary>Material programs that failed, with the reason (for the UI).</summary>
    public Dictionary<string, string> Failures { get; } = new(StringComparer.Ordinal);

    public string? EnvironmentError => _environment.Error;

    public MaterialRenderer(GameShaderCache shaders, MaterialEnvironment environment)
    {
        _shaders = shaders;
        _environment = environment;
        for (int i = 0; i < _blocks.Length; i++)
        {
            _blocks[i] = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.UniformBuffer, _blocks[i]);
            GL.BufferData(BufferTarget.UniformBuffer, GameShaderCache.BlockSize, IntPtr.Zero, BufferUsageHint.DynamicDraw);
        }
        _materialBlock = _blocks[B.Material];
        GL.BindBuffer(BufferTarget.UniformBuffer, 0);
    }

    /// <summary>
    /// Per-frame blocks shared by every model: view, support buffer, HDR translation, additional info. With
    /// <paramref name="lighting"/>, materials are lit by the game's area preset (light direction and colour, per-category light
    /// cubes); without it, by Cafe Shader Studio's cube and fixed view-space light.
    /// </summary>
    public void BeginFrame(ParticleCamera camera, int width, int height, GameLighting? lighting = null)
    {
        _lighting = lighting is { IsActive: true } ? lighting : null;
        Upload(B.EnvView, MaterialUniforms.EnvView(camera.View, camera.Projection, _lighting?.LightToward, camera.Near, camera.Far,
            new Vector2(width, height)));
        Upload(B.SupportBuffer, GameUniforms.SupportBuffer(width, height));
        Upload(B.HdrTranslate, MaterialUniforms.HdrTranslate());
        Upload(B.AdditionalInfo, MaterialUniforms.AdditionalInfo());
        Upload(B.StaticDepthShadow, new float[4]);
    }

    /// <summary>
    /// Draws the model's visible meshes that have a ready material program; returns the meshes it drew (others need the
    /// fallback). <paramref name="world"/> places the model; <paramref name="pose"/> is its skeleton's current pose;
    /// <paramref name="category"/> is its material light category (which of the preset's light cubes it samples).
    /// </summary>
    /// <param name="pass">Draw only opaque meshes (to the G-buffer, marking stencil 1 for the deferred pass) or only
    /// translucent ones (blended into the light buffer); null draws both.</param>
    /// <param name="background">A sky: opaque meshes don't write depth or mark the stencil, so nothing lights or fogs them.</param>
    public HashSet<MeshData> Draw(ModelData model, Pose pose, Matrix4x4 world, Func<MeshData, bool> isMeshVisible,
        MaterialShaderArchive archive, TextureCache textures, string category = Smo.Graphics.GraphicsValues.DefaultCategory,
        MaterialPass? pass = null, bool background = false)
    {
        int lightCube = _lighting?.CubeFor(category) is > 0 and var cube ? cube : _environment.Cube;
        int lightSphere = _lighting?.SphereFor(category) is > 0 and var sphere ? sphere : _environment.Black;
        var drawn = new HashSet<MeshData>(ReferenceEqualityComparer.Instance);
        if (model.Source is not { } source)
            return drawn;

        var skeleton = source.Skeleton;
        Upload(B.Skeleton, MaterialUniforms.SkeletonPalette(skeleton.MatrixToBoneList ?? [], skeleton.NumSmoothMatrices,
            pose.World, model.Skeleton.InverseBindWorld, world));

        // Opaque first, then translucent (blended, no depth writes).
        foreach (bool translucentPass in new[] { false, true })
        {
            if (pass is { } only && only == MaterialPass.Translucent != translucentPass)
                continue;
            if (translucentPass || background)
            {
                GL.Disable(EnableCap.StencilTest);
            }
            else
            {
                GL.Enable(EnableCap.StencilTest);
                GL.StencilFunc(StencilFunction.Always, 1, 0xFF);
                GL.StencilOp(StencilOp.Keep, StencilOp.Keep, StencilOp.Replace);
                GL.StencilMask(0xFF);
            }
            foreach (var mesh in model.Meshes)
            {
                if (mesh.Source is not { } shape || !isMeshVisible(mesh))
                    continue;                var material = source.Materials[shape.MaterialIndex];
                bool translucent = MaterialShaderArchive.IsTranslucent(material);
                if (translucent != translucentPass)
                    continue;

                if (!_programs.TryGetValue(mesh, out var program))
                    _programs[mesh] = program = archive.Find(material, shape.VertexSkinCount);
                if (program == null)
                {
                    Failures.TryAdd(material.Name, "no alRenderMaterial program matches its options");
                    continue;
                }
                var gl = _shaders.GetMaterial(program, out var state, out string? error);
                if (gl == null)
                {
                    if (state == GameShaderState.Failed && error != null)
                        Failures.TryAdd(material.Name, error);
                    continue;
                }

                DrawMesh(model, mesh, shape, material, program, gl, pose, world, translucent || background, textures, lightCube, lightSphere,
                    blend: translucent);
                drawn.Add(mesh);
            }
        }

        GL.BindVertexArray(0);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.StencilTest);
        GL.DepthMask(true);
        for (int unit = 0; unit < B.TextureUnitCount; unit++)
            GL.BindSampler(unit, 0);
        GL.ActiveTexture(TextureUnit.Texture0);
        return drawn;
    }

    private void DrawMesh(ModelData model, MeshData mesh, Shape shape, Material material, MaterialProgram program, GameShaderProgram gl,
        Pose pose, Matrix4x4 world, bool translucent, TextureCache textures, int lightCube, int lightSphere, bool blend)
    {
        var gpu = GetMesh(mesh, shape, model.Source!, program);
        GL.UseProgram(gl.Handle);

        if (!_materialBlocks.TryGetValue(material, out var materialData))
        {
            var cMat = program.Model.UniformBlocks.Values.FirstOrDefault(b => b.Type == ShaderLibrary.BfshaUniformBlock.BlockType.Material);
            _materialBlocks[material] = materialData = cMat != null ? MaterialUniforms.Material(material, cMat) : new byte[16];
        }
        Upload(B.Material, materialData);
        Upload(B.Shape, MaterialUniforms.Shape(pose.World[shape.BoneIndex] * world, shape.VertexSkinCount));

        for (int i = 0; i < B.BlockCount; i++)
        {
            int buffer = i == B.VertexConstants ? gl.VertexConstantsBuffer
                       : i == B.FragmentConstants ? gl.FragmentConstantsBuffer
                       : _blocks[i];
            GL.BindBufferRange(BufferRangeTarget.UniformBuffer, i, buffer, IntPtr.Zero, GameShaderCache.BlockSize);
        }

        BindTextures(model, material, textures, lightCube, lightSphere);

        // Render state from the material's render infos (display_face, depth) and its translucency.
        string? Info(string name) => material.RenderInfos.TryGetValue(name, out var info) && info.Type == RenderInfoType.String
            ? info.GetValueStrings().FirstOrDefault() : null;
        switch (DoubleSided ? "both" : Info("display_face"))
        {
            case "both": GL.Disable(EnableCap.CullFace); break;
            case "back": GL.Enable(EnableCap.CullFace); GL.CullFace(CullFaceMode.Front); break;
            case "none": GL.Enable(EnableCap.CullFace); GL.CullFace(CullFaceMode.FrontAndBack); break;
            default: GL.Enable(EnableCap.CullFace); GL.CullFace(CullFaceMode.Back); break;
        }
        if (Info("enable_depth_test") == "false") GL.Disable(EnableCap.DepthTest); else GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Lequal);
        GL.DepthMask(!translucent && Info("enable_depth_write") != "false");
        if (blend)
        {
            GL.Enable(EnableCap.Blend);
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        }
        else
        {
            GL.Disable(EnableCap.Blend);
        }

        // Inputs the shader reads but the shape doesn't have take constant defaults (white vertex colour, zero otherwise).
        GL.BindVertexArray(gpu.Vao);
        foreach (var input in gl.InputList)
        {
            if (gpu.Locations.Contains(input.Location))
                continue;
            GL.DisableVertexAttribArray(input.Location);
            if (input.Name == "aColor") GL.VertexAttrib4(input.Location, 1f, 1f, 1f, 1f);
            else GL.VertexAttrib4(input.Location, 0f, 0f, 0f, 0f);
        }
        GL.DrawElements(PrimitiveType.Triangles, gpu.IndexCount, DrawElementsType.UnsignedInt, 0);
    }

    private void BindTextures(ModelData model, Material material, TextureCache textures, int lightCube, int lightSphere)
    {
        var assigns = material.ShaderAssign.SamplerAssigns;
        for (int unit = 0; unit < B.TextureUnitCount; unit++)
        {
            var target = unit is B.LightCube or B.UnknownCube ? TextureTarget.TextureCubeMap : TextureTarget.Texture2D;
            int handle = unit switch
            {
                B.LightCube or B.UnknownCube => lightCube,
                B.DirectionalLight => _lighting?.DirectionalLightTexture ?? _environment.DirectionalLight,
                B.LightSphere => lightSphere,
                B.ShadowMap => _environment.White,
                _ => 0,
            };
            int sampler = 0;
            if (B.MaterialSamplers[unit] is { } symbol)
            {
                // Shader sampler → material sampler (sampler assign) → texture reference in the same position.
                handle = _environment.White;
                if (assigns.TryGetValue(symbol, out var assigned))
                {
                    int index = material.Samplers.IndexOf(assigned.String);
                    if (index >= 0 && index < material.TextureRefs.Count)
                    {
                        string name = material.TextureRefs[index].Name;
                        if (model.FindTexture(name) is { } entry && textures.Get(entry, thumbnail: false) is { } texture)
                            handle = texture.Handle;
                        sampler = Sampler(material.Samplers[index].TexSampler);
                    }
                }
            }
            GL.ActiveTexture(TextureUnit.Texture0 + unit);
            GL.BindTexture(target, handle == 0 ? _environment.White : handle);
            GL.BindSampler(unit, sampler);
        }
    }

    /// <summary>Whether every texture the model's materials refer to has finished decoding (or failed).</summary>
    public static bool TexturesReady(ModelData model, TextureCache textures)
    {
        if (model.Source is not { } source)
            return true;
        foreach (var material in source.Materials.Values)
            foreach (var reference in material.TextureRefs)
                if (model.FindTexture(reference.Name) is { } entry && textures.Get(entry, false, out var error) == null && error == null)
                    return false;
        return true;
    }

    private int Sampler(TexSampler texSampler)
    {
        var key = (texSampler.ClampX, texSampler.ClampY);
        if (_samplers.TryGetValue(key, out int sampler))
            return sampler;
        static int Wrap(GX2TexClamp clamp) => clamp switch
        {
            GX2TexClamp.Mirror => (int)TextureWrapMode.MirroredRepeat,
            GX2TexClamp.Clamp or GX2TexClamp.ClampToEdge or GX2TexClamp.ClampHalfBorder or GX2TexClamp.ClampBorder => (int)TextureWrapMode.ClampToEdge,
            GX2TexClamp.MirrorOnce or GX2TexClamp.MirrorOnceHalfBorder or GX2TexClamp.MirrorOnceBorder => 0x8743, // GL_MIRROR_CLAMP_TO_EDGE
            _ => (int)TextureWrapMode.Repeat,
        };
        sampler = GL.GenSampler();
        GL.SamplerParameter(sampler, SamplerParameterName.TextureWrapS, Wrap(key.ClampX));
        GL.SamplerParameter(sampler, SamplerParameterName.TextureWrapT, Wrap(key.ClampY));
        GL.SamplerParameter(sampler, SamplerParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.SamplerParameter(sampler, SamplerParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.SamplerParameter(sampler, SamplerParameterName.TextureMaxAnisotropyExt, 8f);
        _samplers[key] = sampler;
        return sampler;
    }

    /// <summary>
    /// Uploads a shape's raw vertex buffers, each attribute at the location the BFSHA assigns its name (_p0, _n0, …),
    /// as four floats. Blend indices are read by the shader as integer bits, so they're stored as such.
    /// </summary>
    private GpuMesh GetMesh(MeshData mesh, Shape shape, Model model, MaterialProgram program)
    {
        if (_meshes.TryGetValue(mesh, out var gpu))
            return gpu;
        var helper = new VertexBufferHelper(model.VertexBuffers[shape.VertexBufferIndex], Syroot.BinaryData.ByteOrder.LittleEndian);
        int vao = GL.GenVertexArray();
        GL.BindVertexArray(vao);
        var buffers = new List<int>();
        var locations = new HashSet<int>();
        foreach (var attribute in helper.Attributes)
        {
            if (!program.Model.Attributes.TryGetValue(attribute.Name, out var bfshaAttribute) || bfshaAttribute.Location < 0)
                continue;
            bool integer = attribute.Name.StartsWith("_i", StringComparison.Ordinal);
            var data = new float[attribute.Data.Length * 4];
            for (int v = 0; v < attribute.Data.Length; v++)
            {
                var d = attribute.Data[v];
                if (integer)
                {
                    data[v * 4] = BitConverter.Int32BitsToSingle((int)d.X);
                    data[v * 4 + 1] = BitConverter.Int32BitsToSingle((int)d.Y);
                    data[v * 4 + 2] = BitConverter.Int32BitsToSingle((int)d.Z);
                    data[v * 4 + 3] = BitConverter.Int32BitsToSingle((int)d.W);
                }
                else
                {
                    data[v * 4] = d.X; data[v * 4 + 1] = d.Y; data[v * 4 + 2] = d.Z; data[v * 4 + 3] = d.W;
                }
            }
            int buffer = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ArrayBuffer, buffer);
            GL.BufferData(BufferTarget.ArrayBuffer, data.Length * sizeof(float), data, BufferUsageHint.StaticDraw);
            GL.EnableVertexAttribArray(bfshaAttribute.Location);
            GL.VertexAttribPointer(bfshaAttribute.Location, 4, VertexAttribPointerType.Float, false, 16, 0);
            buffers.Add(buffer);
            locations.Add(bfshaAttribute.Location);
        }

        int indexBuffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, indexBuffer);
        GL.BufferData(BufferTarget.ElementArrayBuffer, mesh.Indices.Length * sizeof(uint), mesh.Indices, BufferUsageHint.StaticDraw);
        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);

        gpu = new GpuMesh { Vao = vao, IndexBuffer = indexBuffer, IndexCount = mesh.Indices.Length, Buffers = buffers.ToArray(), Locations = locations };
        _meshes[mesh] = gpu;
        return gpu;
    }

    private void Upload(int block, float[] data) => Upload(block, MemoryMarshal.AsBytes(data.AsSpan()).ToArray());

    private void Upload(int block, byte[] data)
    {
        GL.BindBuffer(BufferTarget.UniformBuffer, _blocks[block]);
        GL.BufferSubData(BufferTarget.UniformBuffer, IntPtr.Zero, Math.Min(data.Length, GameShaderCache.BlockSize), data);
        GL.BindBuffer(BufferTarget.UniformBuffer, 0);
    }

    /// <summary>Frees GPU data for a model no longer shown.</summary>
    public void Release(ModelData model)
    {
        foreach (var mesh in model.Meshes)
        {
            if (_meshes.Remove(mesh, out var gpu))
            {
                GL.DeleteVertexArray(gpu.Vao);
                GL.DeleteBuffer(gpu.IndexBuffer);
                foreach (int buffer in gpu.Buffers)
                    GL.DeleteBuffer(buffer);
            }
            _programs.Remove(mesh);
        }
    }

    public void Dispose()
    {
        foreach (var gpu in _meshes.Values)
        {
            GL.DeleteVertexArray(gpu.Vao);
            GL.DeleteBuffer(gpu.IndexBuffer);
            foreach (int buffer in gpu.Buffers)
                GL.DeleteBuffer(buffer);
        }
        _meshes.Clear();
        foreach (int buffer in _blocks)
            GL.DeleteBuffer(buffer);
        foreach (int sampler in _samplers.Values)
            GL.DeleteSampler(sampler);
    }
}
