using System.Text;
using System.Text.RegularExpressions;

namespace OdysseyParticleStudio.Vfx.Shaders;

/// <summary>A translated game program ready to compile: GLSL for both stages, its vertex inputs and compiled-in constants.</summary>
public interface IShaderProgramSource
{
    string Vertex { get; }
    string Fragment { get; }
    IReadOnlyList<GameShaderInput> Inputs { get; }
    byte[] VertexConstants { get; }
    byte[] FragmentConstants { get; }
}

/// <summary>Text rewrites shared by the particle and material shader sources.</summary>
internal static class ShaderText
{
    private static readonly Regex BlockRegex = new(@"layout \(binding = \d+, std1[34]0\) uniform _(\w+)", RegexOptions.Compiled);
    private static readonly Regex StorageRegex = new(@"layout \(binding = \d+, std430\) buffer _(\w+)", RegexOptions.Compiled);
    private static readonly Regex SamplerRegex = new(@"layout \(binding = \d+\) uniform (\w+) (\w+);", RegexOptions.Compiled);
    private static readonly Regex InputRegex = new(@"layout \(location = (\d+)\) in vec4 (\w+);", RegexOptions.Compiled);
    private static readonly Regex OutputRegex = new(@"layout \(location = (\d+)\) out vec4 (\w+);", RegexOptions.Compiled);

    /// <summary>Rewrites uniform block and sampler bindings: <paramref name="block"/> maps a block name, <paramref name="sampler"/> a (name, type).</summary>
    public static string RemapBindings(string glsl, Func<string, int> block, Func<string, string, int> sampler)
    {
        glsl = BlockRegex.Replace(glsl, m => $"layout (binding = {block(m.Groups[1].Value)}, std140) uniform _{m.Groups[1].Value}");
        glsl = StorageRegex.Replace(glsl, m => $"layout (binding = 0, std430) buffer _{m.Groups[1].Value}");
        glsl = SamplerRegex.Replace(glsl, m =>
            $"layout (binding = {sampler(m.Groups[2].Value, m.Groups[1].Value)}) uniform {m.Groups[1].Value} {m.Groups[2].Value};");
        return glsl;
    }

    public static List<GameShaderInput> Inputs(string vertex) =>
        InputRegex.Matches(vertex).Select(m => new GameShaderInput(m.Groups[2].Value, int.Parse(m.Groups[1].Value))).ToList();

    /// <summary>
    /// Turns every fragment output into a plain global and writes one colour (<c>ops_Color</c>, location 0) on each exit
    /// from main; <paramref name="colorStatement"/> builds the statement from the output names.
    /// </summary>
    public static string WriteSingleColor(string fragment, Func<IReadOnlyList<string>, string> colorStatement, out IReadOnlyList<string> outputs)
    {
        outputs = OutputRegex.Matches(fragment).Select(m => m.Groups[2].Value).ToList();
        fragment = OutputRegex.Replace(fragment, m => $"vec4 {m.Groups[2].Value};");
        string statement = colorStatement(outputs);

        if (GameShaderSource.DebugGeometry)
        {
            // Diagnostic: show raw coverage (no discards, solid magenta) to separate vertex from fragment problems.
            statement = "ops_Color = vec4(1.0, 0.0, 1.0, 0.6);";
            fragment = Regex.Replace(fragment, @"\bdiscard;", ";");
        }

        var sb = new StringBuilder(fragment.Length + 512);
        int mainIndex = fragment.IndexOf("void main()", StringComparison.Ordinal);
        if (mainIndex < 0)
            throw new InvalidOperationException("Fragment shader has no main().");
        sb.Append(fragment, 0, mainIndex);
        sb.AppendLine("layout (location = 0) out vec4 ops_Color;");
        sb.AppendLine("void ops_WriteColor() { " + statement + " }");
        string body = fragment[mainIndex..];
        body = Regex.Replace(body, @"\breturn;", "{ ops_WriteColor(); return; }");
        int lastBrace = body.LastIndexOf('}');
        body = body[..lastBrace] + "    ops_WriteColor();\n}" + body[(lastBrace + 1)..];
        sb.Append(body);
        return sb.ToString();
    }

    public static (TranslatedStage Vertex, TranslatedStage Fragment) Stages(TranslatedProgram program)
    {
        var vs = program.GetStage(ShaderStageKind.Vertex) ?? throw new InvalidOperationException("Program has no vertex stage.");
        var fs = program.GetStage(ShaderStageKind.Fragment) ?? throw new InvalidOperationException("Program has no fragment stage.");
        if (vs.Error != null) throw new InvalidOperationException($"Vertex translation failed: {vs.Error}");
        if (fs.Error != null) throw new InvalidOperationException($"Fragment translation failed: {fs.Error}");
        return (vs, fs);
    }
}
