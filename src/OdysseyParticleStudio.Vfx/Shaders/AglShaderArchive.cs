using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace OdysseyParticleStudio.Vfx.Shaders;

/// <summary>A variation macro of an agl program: the #define the archive's compiler substitutes, with its allowed values.</summary>
public sealed record AglMacro(string Name, IReadOnlyList<string> Values);

/// <summary>A program of an agl shader archive: one source file per stage plus its variation macros.</summary>
public sealed record AglProgram(string Name, int VertexSource, int FragmentSource, IReadOnlyList<AglMacro> Macros);

/// <summary>
/// An agl shader source archive (.sharc, magic AAHS, version 13), as SMO's ShaderData/al*.szs ship next to the compiled
/// .sharcb: a program table (stage source indices, variation macros, uniform layouts) and the GLSL sources. The sources
/// target GX2/NVN and, through <c>AGL_TARGET_GL</c>, desktop GL, so <see cref="BuildStage"/> can produce compilable text
/// for any variation. The sources are game data: they're read from the user's romfs and never stored.
/// </summary>
public sealed partial class AglShaderArchive
{
    public string Name { get; }
    public IReadOnlyList<AglProgram> Programs { get; }

    /// <summary>Source files by index (as programs refer to them) with their names.</summary>
    public IReadOnlyList<(string Name, string Text)> Sources { get; }

    private AglShaderArchive(string name, IReadOnlyList<AglProgram> programs, IReadOnlyList<(string, string)> sources)
    {
        Name = name;
        Programs = programs;
        Sources = sources;
    }

    public AglProgram? FindProgram(string name) => Programs.FirstOrDefault(p => p.Name == name);

    public static bool IsSourceArchive(ReadOnlySpan<byte> data) => data.Length > 20 && data[..4].SequenceEqual("AAHS"u8);

    public static AglShaderArchive Read(ReadOnlySpan<byte> data)
    {
        if (!IsSourceArchive(data))
            throw new InvalidDataException("Not an agl shader source archive (AAHS).");
        int nameLength = I32(data, 0x10);
        string name = CString(data.Slice(0x14, nameLength));
        int p = 0x14 + nameLength;

        var programs = new List<AglProgram>();
        int programsEnd = p + I32(data, p);
        int programCount = I32(data, p + 4);
        int q = p + 8;
        for (int i = 0; i < programCount; i++)
        {
            int size = I32(data, q);
            programs.Add(ReadProgram(data.Slice(q, size)));
            q += size;
        }

        var sources = new List<(string, string)>();
        p = programsEnd;
        int sourceCount = I32(data, p + 4);
        q = p + 8;
        for (int i = 0; i < sourceCount; i++)
        {
            int size = I32(data, q), nameLen = I32(data, q + 4), textLen = I32(data, q + 8);
            string sourceName = CString(data.Slice(q + 16, nameLen));
            var text = data.Slice(q + 16 + nameLen, textLen);
            if (text.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
                text = text[3..];
            sources.Add((sourceName, CString(text).Replace("\r\n", "\n")));
            q += size;
        }
        return new AglShaderArchive(name, programs, sources);
    }

    /// <summary>
    /// A program record: size, name length, eight stage source indices (i16; vertex at 0, fragment at 2, −1 for none),
    /// the name, four macro arrays (empty in SMO), then the variation macros: name and allowed values.
    /// </summary>
    private static AglProgram ReadProgram(ReadOnlySpan<byte> record)
    {
        int nameLength = I32(record, 4);
        short vertex = BinaryPrimitives.ReadInt16LittleEndian(record[8..]);
        short fragment = BinaryPrimitives.ReadInt16LittleEndian(record[12..]);
        string name = CString(record.Slice(24, nameLength));
        int p = 24 + nameLength;
        for (int i = 0; i < 4; i++)
            p += I32(record, p);

        var macros = new List<AglMacro>();
        int count = I32(record, p + 4);
        int q = p + 8;
        for (int i = 0; i < count; i++)
        {
            int size = I32(record, q), macroNameLength = I32(record, q + 4), valueCount = I32(record, q + 8);
            string macroName = CString(record.Slice(q + 16, macroNameLength));
            var values = new List<string>();
            int v = q + 16 + macroNameLength;
            for (int j = 0; j < valueCount; j++)
            {
                int end = record[v..].IndexOf((byte)0);
                values.Add(Encoding.UTF8.GetString(record.Slice(v, end)));
                v += end + 1;
            }
            macros.Add(new AglMacro(macroName, values));
            q += size;
        }
        return new AglProgram(name, vertex, fragment, macros);
    }

    /// <summary>
    /// The GLSL for one stage of <paramref name="program"/>: a desktop preamble (<c>#version 450</c>, <c>AGL_TARGET_GL</c>, the
    /// stage define), the stage's source with its <c>#include</c>s expanded once each (in place), and each macro in
    /// <paramref name="macros"/> substituted into its <c>#define</c> as the archive's compiler does.
    /// </summary>
    public string BuildStage(AglProgram program, bool fragment, IReadOnlyDictionary<string, string>? macros = null)
    {
        int index = fragment ? program.FragmentSource : program.VertexSource;
        if (index < 0 || index >= Sources.Count)
            throw new InvalidDataException($"{Name}/{program.Name} has no {(fragment ? "fragment" : "vertex")} source.");
        var text = new StringBuilder();
        text.Append("#version 450 core\n");
        text.Append("#define AGL_TARGET_GL\n");
        text.Append(fragment ? "#define AGL_FRAGMENT_SHADER\n" : "#define AGL_VERTEX_SHADER\n");
        // Deprecated names the sources still use.
        text.Append("#define texture2D texture\n#define textureCube texture\n#define texture2DLod textureLod\n#define textureCubeLod textureLod\n");
        var included = new HashSet<int>();
        Expand(index, text, included, macros ?? new Dictionary<string, string>(), 0);
        // Comments are in Japanese. Drivers take the text as ANSI, where best-fit mapping turns full-width punctuation
        // (＊／, ＃) into ASCII that ends comments or starts directives, so non-ASCII characters become spaces.
        for (int i = 0; i < text.Length; i++)
            if (text[i] > '~')
                text[i] = ' ';
        return text.ToString();
    }

    private void Expand(int index, StringBuilder text, HashSet<int> included, IReadOnlyDictionary<string, string> macros, int depth)
    {
        if (depth > 32 || !included.Add(index))
            return;
        var (name, source) = Sources[index];
        text.Append("#line 1 ").Append(index).Append('\n');
        int lineNumber = 0;
        foreach (string line in source.Split('\n'))
        {
            lineNumber++;
            if (IncludeLine().Match(line) is { Success: true } include)
            {
                int target = Sources.ToList().FindIndex(s => s.Name == include.Groups[1].Value);
                if (target < 0)
                    throw new InvalidDataException($"{Name}: {name} includes {include.Groups[1].Value}, which the archive doesn't have.");
                Expand(target, text, included, macros, depth + 1);
                text.Append("#line ").Append(lineNumber + 1).Append(' ').Append(index).Append('\n');
                continue;
            }
            if (DefineLine().Match(line) is { Success: true } define && macros.TryGetValue(define.Groups[1].Value, out var value))
            {
                text.Append("#define ").Append(define.Groups[1].Value).Append(" (").Append(value).Append(")\n");
                continue;
            }
            text.Append(line).Append('\n');
        }
    }

    [GeneratedRegex("^\\s*#\\s*include\\s+\"([^\"]+)\"")]
    private static partial Regex IncludeLine();

    [GeneratedRegex("^\\s*#\\s*define\\s+(\\w+)\\b(?!\\()")]
    private static partial Regex DefineLine();

    private static int I32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    private static string CString(ReadOnlySpan<byte> data)
    {
        int end = data.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end >= 0 ? data[..end] : data);
    }
}
