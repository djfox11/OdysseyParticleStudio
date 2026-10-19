namespace OdysseyParticleStudio.Vfx.Shaders;

/// <summary>
/// Fixed binding points for SMO's model material shaders (alRenderMaterial). The translated programs keep their BNSH
/// reflection names, and across SMO's materials each name always corresponds to the same BFSHA symbol (checked with
/// <c>Probe bfshasurvey</c>), so bindings are assigned by name.
/// </summary>
public static class MaterialShaderBindings
{
    // Uniform blocks (BFSHA symbol in brackets)
    public const int SupportBuffer = 0;
    public const int EnvView = 1;            // MdlEnvView (cMdlEnvView)
    public const int Material = 2;           // Mat (cMat)
    public const int Skeleton = 3;           // MdlMtx (skel)
    public const int Shape = 4;              // Shp (shape)
    public const int AdditionalInfo = 5;     // ModelAdditionalInfo (cModelAdditionalInfo)
    public const int HdrTranslate = 6;       // HDRTranslate (cHdrTranslate)
    public const int StaticDepthShadow = 7;  // StaticDepthShadow (cStaticDepthShadow)
    public const int VertexConstants = 8;
    public const int FragmentConstants = 9;
    public const int Unknown = 10;
    public const int BlockCount = 11;

    // Texture units
    public const int BaseColor = 0;          // cTextureBaseColor (_a0)
    public const int Normal = 1;             // cTextureNormal (_n0)
    public const int Uniform0 = 2;           // cTextureUniform0..4 (_u0.._u4) → units 2..6
    public const int LightSphere = 7;        // cTextureMaterialLightSphere (_m1)
    public const int LightCube = 8;          // cTextureMaterialLightCube (_m0)
    public const int ShadowMap = 9;          // cShadowMap
    public const int DirectionalLight = 10;  // cDirectionalLightColor (vertex stage)
    public const int Unknown2D = 11;         // also the sky's second texture (uTexture1, _a1)
    public const int UnknownCube = 12;
    public const int TextureUnitCount = 13;

    /// <summary>The material sampler symbol (shader sampler assign key) bound at each unit, or null for system textures.</summary>
    public static readonly string?[] MaterialSamplers = ["_a0", "_n0", "_u0", "_u1", "_u2", "_u3", "_u4", null, null, null, null, "_a1", null];

    public static int BlockFor(string name, ShaderStageKind stage) => name switch
    {
        "support_buffer" => SupportBuffer,
        "MdlEnvView" => EnvView,
        "Mat" or "mat" => Material, // alRenderSky names it in lower case
        "MdlMtx" => Skeleton,
        "Shp" => Shape,
        "ModelAdditionalInfo" => AdditionalInfo,
        "HDRTranslate" => HdrTranslate,
        "StaticDepthShadow" => StaticDepthShadow,
        "vp_c1" => VertexConstants,
        "fp_c1" => FragmentConstants,
        _ => Unknown,
    };

    public static int TextureUnitFor(string name, string samplerType) => name switch
    {
        "cTextureBaseColor" or "uTexture0" => BaseColor, // uTexture0/1: alRenderSky's _a0/_a1
        "cTextureNormal" => Normal,
        "cTextureUniform0" => Uniform0,
        "cTextureUniform1" => Uniform0 + 1,
        "cTextureUniform2" => Uniform0 + 2,
        "cTextureUniform3" => Uniform0 + 3,
        "cTextureUniform4" => Uniform0 + 4,
        "cTextureMaterialLightSphere" => LightSphere,
        "cTextureMaterialLightCube" => LightCube,
        "cShadowMap" => ShadowMap,
        "cDirectionalLightColor" => DirectionalLight,
        _ => samplerType == "samplerCube" ? UnknownCube : Unknown2D,
    };
}

/// <summary>
/// An alRenderMaterial program prepared for the preview: bindings rewritten to <see cref="MaterialShaderBindings"/>. The
/// G-buffer outputs stay where the game writes them (light buffer 0, world normal 1, linear depth 2, base colour 3), so
/// a single-target framebuffer keeps the light buffer (what Cafe Shader Studio displays) and the deferred pass can read
/// the rest. Pure text; no GL calls.
/// </summary>
public sealed class MaterialShaderSource : IShaderProgramSource
{
    public required string Vertex { get; init; }
    public required string Fragment { get; init; }

    /// <summary>Vertex inputs (reflection names such as aPosition); locations equal the BFSHA attribute locations.</summary>
    public required IReadOnlyList<GameShaderInput> Inputs { get; init; }

    public required byte[] VertexConstants { get; init; }
    public required byte[] FragmentConstants { get; init; }

    public static MaterialShaderSource Create(TranslatedProgram program)
    {
        var (vs, fs) = ShaderText.Stages(program);
        string vertex = ShaderText.RemapBindings(vs.AnnotatedGlsl,
            block => MaterialShaderBindings.BlockFor(block, ShaderStageKind.Vertex), MaterialShaderBindings.TextureUnitFor);
        string fragment = ShaderText.RemapBindings(fs.AnnotatedGlsl,
            block => MaterialShaderBindings.BlockFor(block, ShaderStageKind.Fragment), MaterialShaderBindings.TextureUnitFor);
        if (GameShaderSource.DebugGeometry)
            fragment = ShaderText.WriteSingleColor(fragment, _ => "", out _);

        return new MaterialShaderSource
        {
            Vertex = vertex,
            Fragment = fragment,
            Inputs = ShaderText.Inputs(vertex),
            VertexConstants = vs.Constants,
            FragmentConstants = fs.Constants,
        };
    }
}
