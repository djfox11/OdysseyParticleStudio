using System.Numerics;
using System.Runtime.InteropServices;
using OdysseyParticleStudio.Smo.Actors;
using OdysseyParticleStudio.Smo.Graphics;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// The game's deferred lighting pass (alDeferredShading, compiled from the romfs source): reads the material G-buffer and
/// adds the area's directional light (diffuse N·L/π × colour × albedo) and, for presets that fog in this pass, distance
/// and height fog. Its output is blended as the game blends it: colour added, the light buffer scaled by alpha (AO ×
/// fog transmittance). Only pixels the opaque materials marked in the stencil are touched.
/// </summary>
public sealed class DeferredShading : IDisposable
{
    /// <summary>LightEnv values from SystemData/ProjectGraphicsParam.szs (ProjectParam), shared by all lighting shaders.</summary>
    public const float LightUnitScale = 1000, LineLightAntiArtifact = 12, MinRoughnessGGX = 0.16f, SphereLightDiffuseAdd = 0.5f, SpecularScale = 1;

    private readonly AglShaderLibrary _shaders;
    private readonly int _triangleVao, _triangleVbo, _fogQuadVao, _fogQuadVbo;
    private readonly int _white, _blackCube, _noise;
    private AglUniformBlock? _envView, _fog, _lightEnv, _hdr;

    public DeferredShading(AglShaderLibrary shaders)
    {
        _shaders = shaders;
        float[] triangle = [-1, -1, 0, 1, 3, -1, 0, 1, -1, 3, 0, 1];
        _triangleVao = GL.GenVertexArray();
        _triangleVbo = GL.GenBuffer();
        GL.BindVertexArray(_triangleVao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _triangleVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, triangle.Length * sizeof(float), triangle, BufferUsageHint.StaticDraw);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 4, VertexAttribPointerType.Float, false, 4 * sizeof(float), 0);
        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);

        // alRenderFog's quad: positions ±0.5 (doubled by the shader) and texture coordinates as GL samples the depth (its GL
        // path doesn't flip them).
        float[] quad = [-0.5f, -0.5f, 0, 0, 0, 0.5f, -0.5f, 0, 1, 0, -0.5f, 0.5f, 0, 0, 1, 0.5f, 0.5f, 0, 1, 1];
        _fogQuadVao = GL.GenVertexArray();
        _fogQuadVbo = GL.GenBuffer();
        GL.BindVertexArray(_fogQuadVao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _fogQuadVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, quad.Length * sizeof(float), quad, BufferUsageHint.StaticDraw);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 5 * sizeof(float), 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, 5 * sizeof(float), 3 * sizeof(float));
        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);

        _white = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _white);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, new byte[] { 255, 255, 255, 255 });
        GL.BindTexture(TextureTarget.Texture2D, 0);
        _blackCube = GL.GenTexture();
        GL.BindTexture(TextureTarget.TextureCubeMap, _blackCube);
        for (int face = 0; face < 6; face++)
            GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, PixelInternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, new byte[4]);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        _noise = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture3D, _noise);
        GL.TexImage3D(TextureTarget.Texture3D, 0, PixelInternalFormat.R8, 1, 1, 1, 0, PixelFormat.Red, PixelType.UnsignedByte, new byte[] { 128 });
        GL.BindTexture(TextureTarget.Texture3D, 0);
    }

    /// <summary>Why the pass couldn't run last frame, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Lights the opaque G-buffer in <paramref name="targets"/> (depth must be resolved) with <paramref name="lighting"/>.</summary>
    public void Apply(ParticleCamera camera, SceneTargets targets, GameLighting lighting)
    {
        if (lighting.Preset is not { } preset)
            return;
        var zFog = preset.Fog.Enabled && preset.Fog.Deferred;
        var yFog = preset.YFog.Enabled && preset.YFog.Deferred && lighting.HeightFog;
        var program = _shaders.Get("alDeferredShading", "alDeferredShading", new Dictionary<string, string>
        {
            ["SPECULAR_GGX_TYPE"] = "0",
            ["AO_TYPE"] = "0",
            ["IS_USE_ADJUST_REDUCE_BUFFER"] = "0",
            ["IS_COMPOSE_SSAO"] = "0",
            ["IS_ENABLE_Z_FOG"] = zFog ? preset.Fog.NoiseIntensity > 0 ? "2" : "1" : "0",
            ["IS_ENABLE_Y_FOG"] = yFog ? preset.YFog.NoiseIntensity > 0 ? "2" : "1" : "0",
            ["FOG_BLEND_TYPE"] = "0",
            ["Y_FOG_DISTANCE_SLOPE"] = yFog ? Math.Clamp(preset.YFog.DistanceSlope, 0, 2).ToString() : "0",
            ["IS_APPLY_SKY"] = (zFog || yFog) && preset.Fog.ApplySky && lighting.StageCube != 0 ? "1" : "0",
        });
        if (program == null)
        {
            Error = _shaders.Failures.LastOrDefault().Value;
            return;
        }
        Error = null;

        var envLayout = program.Block("MdlEnvView");
        if (envLayout != null)
        {
            _envView ??= new AglUniformBlock(envLayout);
            _envView.SetBytes(MaterialUniforms.EnvView(camera.View, camera.Projection, lighting.LightToward, camera.Near, camera.Far,
                new Vector2(targets.Width, targets.Height)));
            // The GL path doesn't flip the screen ray (the NVN one does), so tan(fovy/2) keeps its sign here.
            _envView.Set("cTanFovyHalf", new Vector2(1 / camera.Projection.M11, 1 / camera.Projection.M22));
        }
        if (program.Block("Fog") is { } fogLayout)
        {
            _fog ??= new AglUniformBlock(fogLayout);
            FogUniforms.Fill(_fog, preset, camera.View, lighting.Elevation);
        }
        if (program.Block("LightEnv") is { } lightEnvLayout)
        {
            _lightEnv ??= LightEnv(lightEnvLayout);
        }
        if (program.Block("HDRTranslate") is { } hdrLayout)
        {
            _hdr ??= new AglUniformBlock(hdrLayout);
            _hdr.Set("uHDRPower", 4f);
            _hdr.Set("uDynamicRange", 1024f);
        }

        targets.BindLightBuffer();
        GL.Disable(EnableCap.DepthTest);
        GL.DepthMask(false);
        GL.Disable(EnableCap.CullFace);
        GL.Enable(EnableCap.StencilTest);
        GL.StencilFunc(StencilFunction.Equal, 1, 0xFF);
        GL.StencilOp(StencilOp.Keep, StencilOp.Keep, StencilOp.Keep);
        GL.StencilMask(0);
        GL.Enable(EnableCap.Blend);
        GL.BlendEquation(BlendEquationMode.FuncAdd);
        GL.BlendFuncSeparate(BlendingFactorSrc.One, BlendingFactorDest.SrcAlpha, BlendingFactorSrc.Zero, BlendingFactorDest.One);

        program.Use();
        if (_envView != null) program.Bind("MdlEnvView", _envView);
        if (_fog != null) program.Bind("Fog", _fog);
        if (_lightEnv != null) program.Bind("LightEnv", _lightEnv);
        if (_hdr != null) program.Bind("HDRTranslate", _hdr);
        program.BindTexture("cBaseColor", TextureTarget.Texture2D, targets.BaseColor);
        program.BindTexture("cWorldNormal", TextureTarget.Texture2D, targets.WorldNormal);
        program.BindTexture("cViewDepth", TextureTarget.Texture2D, targets.LinearDepth);
        program.BindTexture("cHalfViewDepth", TextureTarget.Texture2D, targets.LinearDepth);
        program.BindTexture("cTexCubeMapSky", TextureTarget.TextureCubeMap, lighting.StageCube != 0 ? lighting.StageCube : _blackCube);
        program.BindTexture("cPrePassShadow", TextureTarget.Texture2D, _white);
        program.BindTexture("cSSAO", TextureTarget.Texture2D, _white);
        program.BindTexture("cNoise3D", TextureTarget.Texture3D, _noise);
        program.BindTexture("cDirectionalLightColor", TextureTarget.Texture2D, lighting.DirectionalLightTexture);
        GL.BindVertexArray(_triangleVao);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

        GL.BindVertexArray(0);
        GL.UseProgram(0);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.StencilTest);
        GL.StencilMask(0xFF);
        GL.DepthMask(true);
        GL.Enable(EnableCap.DepthTest);
        for (int unit = 0; unit < 16; unit++)
            GL.BindSampler(unit, 0);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>
    /// The separate fog pass (alRenderFog) for presets that don't fog in the deferred pass: distance fog and, with
    /// <see cref="GameLighting.HeightFog"/>, height fog, over the opaque pixels. The sky the game tints fog with
    /// (IsApplySky) isn't rendered yet, so fog keeps its own colour.
    /// </summary>
    public void ApplyFog(ParticleCamera camera, SceneTargets targets, GameLighting lighting)
    {
        if (lighting.Preset is not { } preset)
            return;
        bool zFog = preset.Fog.Enabled && !preset.Fog.Deferred;
        bool yFog = preset.YFog.Enabled && !preset.YFog.Deferred && lighting.HeightFog;
        if (!zFog && !yFog)
            return;
        var program = _shaders.Get("alRenderFog", "alRenderFog", new Dictionary<string, string>
        {
            ["IS_ENABLE_Z_FOG"] = zFog ? preset.Fog.NoiseIntensity > 0 ? "2" : "1" : "0",
            ["IS_ENABLE_Y_FOG"] = yFog ? preset.YFog.NoiseIntensity > 0 ? "2" : "1" : "0",
            ["IS_APPLY_SKY"] = preset.Fog.ApplySky && lighting.StageCube != 0 ? "1" : "0",
            ["IS_LINEAR_DEPTH"] = "1",
            ["IS_IN_WATER"] = "0",
            ["FOG_BLEND_TYPE"] = Math.Clamp(preset.YFog.BlendType, 0, 4).ToString(),
            ["Y_FOG_DISTANCE_SLOPE"] = yFog ? Math.Clamp(preset.YFog.DistanceSlope, 0, 2).ToString() : "0",
            ["OUTPUT_BLEND_TYPE"] = "0",
        });
        if (program == null)
        {
            Error = _shaders.Failures.LastOrDefault().Value;
            return;
        }
        if (program.Block("MdlEnvView") is { } envLayout)
        {
            _envView ??= new AglUniformBlock(envLayout);
            _envView.SetBytes(MaterialUniforms.EnvView(camera.View, camera.Projection, lighting.LightToward, camera.Near, camera.Far,
                new Vector2(targets.Width, targets.Height)));
            _envView.Set("cTanFovyHalf", new Vector2(1 / camera.Projection.M11, 1 / camera.Projection.M22));
        }
        if (program.Block("Fog") is { } fogLayout)
        {
            _fog ??= new AglUniformBlock(fogLayout);
            FogUniforms.Fill(_fog, preset, camera.View, lighting.Elevation);
        }
        if (program.Block("HDRTranslate") is { } hdrLayout)
        {
            _hdr ??= new AglUniformBlock(hdrLayout);
            _hdr.Set("uHDRPower", 4f);
            _hdr.Set("uDynamicRange", 1024f);
        }

        targets.BindLightBuffer();
        GL.Disable(EnableCap.DepthTest);
        GL.DepthMask(false);
        GL.Disable(EnableCap.CullFace);
        GL.Enable(EnableCap.StencilTest);
        GL.StencilFunc(StencilFunction.Equal, 1, 0xFF);
        GL.StencilOp(StencilOp.Keep, StencilOp.Keep, StencilOp.Keep);
        GL.StencilMask(0);
        GL.Enable(EnableCap.Blend);
        GL.BlendEquation(BlendEquationMode.FuncAdd);
        GL.BlendFuncSeparate(BlendingFactorSrc.One, BlendingFactorDest.SrcAlpha, BlendingFactorSrc.Zero, BlendingFactorDest.One);

        program.Use();
        if (_envView != null) program.Bind("MdlEnvView", _envView);
        if (_fog != null) program.Bind("Fog", _fog);
        if (_hdr != null) program.Bind("HDRTranslate", _hdr);
        program.BindTexture("cDepth", TextureTarget.Texture2D, targets.LinearDepth);
        program.BindTexture("cTexCubeMapSky", TextureTarget.TextureCubeMap, lighting.StageCube != 0 ? lighting.StageCube : _blackCube);
        program.BindTexture("cNoise3D", TextureTarget.Texture3D, _noise);
        program.BindTexture("cCaustics3D", TextureTarget.Texture3D, _noise);
        GL.BindVertexArray(_fogQuadVao);
        GL.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);

        GL.BindVertexArray(0);
        GL.UseProgram(0);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.StencilTest);
        GL.StencilMask(0xFF);
        GL.DepthMask(true);
        GL.Enable(EnableCap.DepthTest);
        for (int unit = 0; unit < 16; unit++)
            GL.BindSampler(unit, 0);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    internal static AglUniformBlock LightEnv(AglBlockLayout layout)
    {
        var block = new AglUniformBlock(layout);
        block.Set("uInvUnitScaleSqr", 1 / (LightUnitScale * LightUnitScale));
        block.Set("uLineLightAntiArtifact", LineLightAntiArtifact);
        block.Set("uMinRoughnessGGX", MinRoughnessGGX);
        block.Set("uSphereLightDiffuseAdd", SphereLightDiffuseAdd);
        block.Set("uSpecularScale", SpecularScale);
        return block;
    }

    public void Dispose()
    {
        GL.DeleteVertexArray(_triangleVao);
        GL.DeleteVertexArray(_fogQuadVao);
        GL.DeleteBuffer(_fogQuadVbo);
        GL.DeleteBuffer(_triangleVbo);
        GL.DeleteTexture(_white);
        GL.DeleteTexture(_blackCube);
        GL.DeleteTexture(_noise);
        foreach (var block in new[] { _envView, _fog, _lightEnv, _hdr })
            block?.Dispose();
    }
}

/// <summary>
/// The Fog uniform block (alDeferredShading, alRenderFog) from a preset's Fog and YFog, as al::FogDirector::updateViewGpu
/// fills it: slopes scaled by 0.001, the distance-fog start negated, and the height-fog start as the view-space height
/// of the fog plane along world up.
/// </summary>
public static class FogUniforms
{
    public const float SlopeScale = 0.001f;

    /// <param name="elevation">The world height the preview's origin stands for: the fog plane moves down by it.</param>
    public static void Fill(AglUniformBlock block, GraphicsPreset preset, Matrix4x4 view, float elevation = 0)
    {
        var fog = preset.Fog;
        var yFog = preset.YFog;
        block.Set("cFogColor", new Vector4(fog.Color.X, fog.Color.Y, fog.Color.Z, fog.Slope * SlopeScale));
        block.Set("cFogStart", -fog.Start);
        block.Set("cFogMax", fog.Max);
        block.Set("cYFogColor", new Vector4(yFog.Color.X, yFog.Color.Y, yFog.Color.Z, yFog.Slope * SlopeScale));
        var axisY = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, view));
        block.Set("cYFogStart", Vector3.Dot(axisY, Vector3.Transform(new Vector3(0, yFog.Start - elevation, 0), view)));
        block.Set("cYFogMax", yFog.Max);
        // World up in view space, and world Z made perpendicular to it.
        block.Set("cViewAxisY", axisY);
        var axisZ = Vector3.TransformNormal(Vector3.UnitZ, view);
        axisZ -= Vector3.Dot(axisZ, axisY) * axisY;
        block.Set("cViewAxisZ", axisZ.LengthSquared() > 1e-8f ? Vector3.Normalize(axisZ) : Vector3.UnitZ);
        block.Set("cYFogDistScale", yFog.DistanceSlopeScale);
        block.Set("cSkyMip", fog.SkyMip);
        block.Set("cNoiseParam", new Vector4(0, 0, 0, fog.NoiseTexCrdScale));
        block.Set("cNoiseParamYFog", new Vector4(0, 0, 0, yFog.NoiseTexCrdScale));
        block.Set("cNoiseScale", new Vector4(fog.NoiseIntensity, yFog.NoiseIntensity, fog.NoiseDistCoef, yFog.NoiseDistCoef));
    }
}
