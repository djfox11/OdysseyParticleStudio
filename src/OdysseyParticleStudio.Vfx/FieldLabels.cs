using EffectLibrary;
using EffectLibrary.EFT2;

namespace OdysseyParticleStudio.Vfx;

public sealed record FieldLabel(string Text, NameConfidence Confidence)
{
    public string Display => Confidence switch
    {
        NameConfidence.Known => Text,
        NameConfidence.Likely => Text,
        _ => Text + "?",
    };
}

/// <summary>
/// Friendly labels for raw numeric emitter fields that are really enums. Names come from EffectLibrary's
/// enums, which were derived from older eft documentation, so each carries a confidence level:
/// <list type="bullet">
/// <item>VolumeType is <see cref="NameConfidence.Likely"/>: in SMO, exactly the 116 emitters with value 15 ("Primitive") have a volume primitive.</item>
/// <item>BillboardType names come from reading how each type's vertex shader builds the particle (camera basis,
/// camera position/direction, emitter plane or velocity), replacing EffectLibrary's older eft names.</item>
/// <item>Combiner process names: colour process 2 and alpha processes 0/3 were checked in fragment shaders.</item>
/// </list>
/// </summary>
public static class FieldLabels
{
    // CalcType: in SMO exactly the 905 type-2 emitters reference compute shaders, and only type 0 has fields/children.
    private static readonly string[] CalcTypes = ["CPU", "GPU (vertex shader)", "GPU (compute)"];

    private static readonly string[] BillboardTypes =
    [
        "Billboard", "Billboard facing camera position", "Y billboard", "Polygon XY", "Polygon XZ",
        "Velocity-aligned billboard", "Velocity-aligned polygon", "Y billboard (parallel)",
    ];

    private static readonly string[] ColorProcesses = ["Colour 0", "Colour 0 × texture", "Lerp colour 1 → colour 0 by texture", "Colour 0 × texture + colour 1"];
    private static readonly string[] AlphaProcesses = ["Alpha 0 × texture", "(Texture − (1 − alpha 0)) × 2", "Alpha 0 × texture red", "Dissolve: (texture − alpha 0) × alpha 1", "Alpha 0 × alpha 1 × texture"];
    private static readonly string[] ShaderTypes = ["Normal", "Distortion", "Custom"];

    private static readonly string[] CompareFunctions = ["Never", "Less", "Equal", "LessEqual", "Greater", "NotEqual", "GreaterEqual", "Always"];

    private static readonly Dictionary<(Type, string), (Func<long, string?> Describe, NameConfidence Confidence)> Labels = new()
    {
        [(typeof(EmitterShapeInfo), nameof(EmitterShapeInfo.VolumeType))] = (EnumName<EmitterFunctions>, NameConfidence.Likely),
        [(typeof(ParticleData), nameof(ParticleData.BillboardType))] = (v => Index(BillboardTypes, v), NameConfidence.Likely),
        [(typeof(EmitterCombiner), nameof(EmitterCombiner.ColorCombinerProcess))] = (v => Index(ColorProcesses, v), NameConfidence.Likely),
        [(typeof(EmitterCombiner), nameof(EmitterCombiner.AlphaCombinerProcess))] = (v => Index(AlphaProcesses, v), NameConfidence.Likely),
        [(typeof(EmitterCombiner), nameof(EmitterCombiner.ShaderType))] = (v => Index(ShaderTypes, v), NameConfidence.Likely),
        [(typeof(EmitterRenderState), nameof(EmitterRenderState.BlendType))] = (EnumName<BlendType>, NameConfidence.Guess),
        [(typeof(EmitterRenderState), nameof(EmitterRenderState.DisplaySide))] = (EnumName<DisplayFaceType>, NameConfidence.Guess),
        [(typeof(EmitterRenderState), nameof(EmitterRenderState.DepthFunc))] = (v => Index(CompareFunctions, v), NameConfidence.Guess),
        [(typeof(EmitterRenderState), nameof(EmitterRenderState.AlphaFunc))] = (v => Index(CompareFunctions, v), NameConfidence.Guess),
        [(typeof(EmitterInfo), nameof(EmitterInfo.FollowType))] = (EnumName<PtclFollowType>, NameConfidence.Guess),
        [(typeof(EmitterInfo), nameof(EmitterInfo.CalcType))] = (v => Index(CalcTypes, v), NameConfidence.Likely),
        [(typeof(TextureAnim), nameof(TextureAnim.PatternAnimType))] = (EnumName<TexturePatternType>, NameConfidence.Guess),
        [(typeof(TextureSampler), nameof(TextureSampler.Filter))] = (EnumName<FilterMode>, NameConfidence.Likely),
        [(typeof(ShaderRefInfo), nameof(ShaderRefInfo.Type))] = (EnumName<ShaderType>, NameConfidence.Guess),
    };

    /// <summary>Returns a label such as "SphereFill" for a field value, or null if the field is not a known enum.</summary>
    public static FieldLabel? Describe(Type declaringType, string fieldName, object? value)
    {
        if (value == null || !Labels.TryGetValue((declaringType, fieldName), out var entry))
            return null;
        try
        {
            var text = entry.Describe(Convert.ToInt64(value));
            return text == null ? null : new FieldLabel(text, entry.Confidence);
        }
        catch (Exception ex) when (ex is InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>Label for <see cref="ColorType"/> values, including the value 3 seen in SMO that EffectLibrary doesn't name.</summary>
    public static string DescribeColorType(ColorType type) => Enum.IsDefined(type) ? type.ToString() : $"Unknown ({(int)type})";

    private static string? EnumName<T>(long value) where T : struct, Enum
    {
        foreach (var v in Enum.GetValues<T>())
            if (Convert.ToInt64(v) == value)
                return v.ToString();
        return null;
    }

    private static string? Index(string[] names, long value) => value >= 0 && value < names.Length ? names[value] : null;
}
