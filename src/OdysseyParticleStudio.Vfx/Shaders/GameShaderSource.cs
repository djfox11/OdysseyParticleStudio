namespace OdysseyParticleStudio.Vfx.Shaders;

/// <summary>Fixed binding points used when the game's shaders are compiled for the preview.</summary>
public static class GameShaderBindings
{
    // Uniform blocks
    public const int SupportBuffer = 0;
    public const int View = 1;
    public const int EmitterStatic = 2;
    public const int EmitterDynamic = 3;
    public const int Custom1 = 4;
    public const int Custom2 = 5;
    public const int CustomReserved = 6;
    public const int HdrTranslate = 7;
    public const int EmitterPlugin = 8;
    public const int VertexConstants = 9;
    public const int FragmentConstants = 10;
    public const int Unknown = 11;
    public const int BlockCount = 12;

    // Texture units
    public const int Texture0 = 0;
    public const int Texture1 = 1;
    public const int Texture2 = 2;
    public const int DepthBuffer = 3;
    public const int FrameBuffer = 4;
    public const int CustomTexture0 = 5;
    public const int CustomCube0 = 6;
    public const int Unknown2D = 7;
    public const int UnknownCube = 8;
    public const int UnknownOther = 9;
    public const int TextureUnitCount = 10;

    public static int BlockFor(string name, ShaderStageKind stage) => name switch
    {
        "support_buffer" => SupportBuffer,
        "sysViewUniformBlock" => View,
        "sysEmitterStaticUniformBlock" => EmitterStatic,
        "sysEmitterDynamicUniformBlock" => EmitterDynamic,
        "sysCustomShaderUniformBlock1" => Custom1,
        "sysCustomShaderUniformBlock2" => Custom2,
        "sysCustomShaderReservedUniformBlockParam" => CustomReserved,
        "HDRTranslate" => HdrTranslate,
        "sysEmitterPluginUniformBlock" => EmitterPlugin,
        "vp_c1" or "gp_c1" => VertexConstants,
        "fp_c1" => FragmentConstants,
        "cp_c1" => VertexConstants,
        _ => Unknown,
    };

    public static int TextureUnitFor(string name, string samplerType) => name switch
    {
        "sysTextureSampler0" => Texture0,
        "sysTextureSampler1" => Texture1,
        "sysTextureSampler2" => Texture2,
        "sysDepthBufferTexture" => DepthBuffer,
        "sysFrameBufferTexture" => FrameBuffer,
        "sysCustomShaderTextureSampler0" => CustomTexture0,
        "sysCustomShaderCubeSampler0" => CustomCube0,
        _ => samplerType == "sampler2D" ? Unknown2D : samplerType == "samplerCube" ? UnknownCube : UnknownOther,
    };
}

/// <summary>A vertex input of a translated vertex shader: reflection name (or raw name) and attribute location.</summary>
public sealed record GameShaderInput(string Name, int Location);

/// <summary>
/// The game's shader program prepared for compilation in the preview: translator bindings rewritten to
/// <see cref="GameShaderBindings"/>, and fragment outputs reduced to one colour. Pure text; no GL calls.
/// </summary>
public sealed class GameShaderSource : IShaderProgramSource
{
    /// <summary>OPS_GAMESHADER_DEBUG=1: render game-shader emitters as solid magenta coverage (diagnostics).</summary>
    public static readonly bool DebugGeometry = Environment.GetEnvironmentVariable("OPS_GAMESHADER_DEBUG") == "1";

    /// <summary>Names of the deferred G-buffer targets that some SMO particle shaders write instead of a colour.</summary>
    public static readonly string[] GBufferOutputs = ["oBaseColor", "oLightBuf", "oWorldNrm", "oMotionVec", "oNormalizedLinearDepth"];

    public required string Vertex { get; init; }
    public required string Fragment { get; init; }
    public required IReadOnlyList<GameShaderInput> Inputs { get; init; }

    /// <summary>True when the fragment shader writes the deferred G-buffer and is composited to a colour here.</summary>
    public required bool WritesGBuffer { get; init; }

    public required byte[] VertexConstants { get; init; }
    public required byte[] FragmentConstants { get; init; }

    public static GameShaderSource Create(TranslatedProgram program)
    {
        var (vs, fs) = ShaderText.Stages(program);
        string vertex = RemapBindings(vs.AnnotatedGlsl, ShaderStageKind.Vertex);
        string fragment = RemapBindings(fs.AnnotatedGlsl, ShaderStageKind.Fragment);
        bool gbuffer = false;
        fragment = ShaderText.WriteSingleColor(fragment, outputs =>
        {
            gbuffer = outputs.Contains("oBaseColor") || outputs.Contains("oLightBuf");
            return ColorStatement(outputs, gbuffer);
        }, out _);

        return new GameShaderSource
        {
            Vertex = vertex,
            Fragment = fragment,
            Inputs = ShaderText.Inputs(vertex),
            WritesGBuffer = gbuffer,
            VertexConstants = vs.Constants,
            FragmentConstants = fs.Constants,
        };
    }

    private static string RemapBindings(string glsl, ShaderStageKind stage) => ShaderText.RemapBindings(glsl,
        block => GameShaderBindings.BlockFor(block, stage),
        (name, type) => GameShaderBindings.TextureUnitFor(name, type));

    /// <summary>
    /// The colour a particle program outputs. G-buffer shaders get a forward composite: image-based light buffer +
    /// albedo lit by a key light through the octahedral-encoded world normal.
    /// </summary>
    private static string ColorStatement(IReadOnlyList<string> outputs, bool gbuffer)
    {
        if (!gbuffer)
        {
            string main = outputs.Contains("sysOutputColor0") ? "sysOutputColor0" : outputs.FirstOrDefault() ?? "vec4(1.0, 0.0, 1.0, 1.0)";
            return $"ops_Color = {main};";
        }
        string ndl = outputs.Contains("oWorldNrm")
            ? "vec2 e = oWorldNrm.xy * 2.0 - 1.0; " +
              "vec3 n = vec3(e, 1.0 - abs(e.x) - abs(e.y)); " +
              "if (n.z < 0.0) n.xy = (1.0 - abs(n.yx)) * vec2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0); " +
              "float ndl = max(dot(normalize(n), normalize(vec3(0.35, 0.8, 0.45))), 0.0); "
            : "float ndl = 1.0; ";
        return ndl +
            (outputs.Contains("oLightBuf") ? "vec3 light = oLightBuf.rgb; " : "vec3 light = vec3(0.0); ") +
            (outputs.Contains("oBaseColor") ? "vec3 albedo = oBaseColor.rgb; " : "vec3 albedo = vec3(0.0); ") +
            "ops_Color = vec4(light + albedo * (0.25 + 0.9 * ndl), 1.0);";
    }
}
