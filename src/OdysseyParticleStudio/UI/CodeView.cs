using System.Numerics;
using ImGuiNET;

namespace OdysseyParticleStudio.UI;

/// <summary>Read-only, virtualized GLSL view with line numbers and light syntax highlighting.</summary>
public sealed class CodeView
{
    private enum TokenKind : byte { Plain, Space, Keyword, Type, Builtin, Number, Comment, Preprocessor, Symbol }

    private readonly record struct Token(int Start, int Length, TokenKind Kind);

    private static readonly HashSet<string> Keywords =
    [
        "layout", "uniform", "in", "out", "inout", "void", "if", "else", "return", "for", "while", "do", "const", "struct",
        "precise", "flat", "smooth", "noperspective", "discard", "break", "continue", "switch", "case", "default", "true",
        "false", "buffer", "readonly", "writeonly", "shared", "highp", "mediump", "lowp", "binding", "location", "std140",
        "std430", "set", "index", "origin_upper_left", "pixel_center_integer",
    ];

    private static readonly HashSet<string> Types =
    [
        "float", "int", "uint", "bool", "double", "vec2", "vec3", "vec4", "ivec2", "ivec3", "ivec4", "uvec2", "uvec3", "uvec4",
        "bvec2", "bvec3", "bvec4", "dvec2", "dvec3", "dvec4", "mat2", "mat3", "mat4", "mat2x2", "mat3x3", "mat4x4",
        "sampler1D", "sampler2D", "sampler3D", "samplerCube", "sampler2DArray", "samplerCubeArray", "sampler2DShadow",
        "sampler2DArrayShadow", "samplerCubeShadow", "isampler2D", "usampler2D", "samplerBuffer", "image2D", "uimage2D",
        "iimage2D", "image3D", "int64_t", "uint64_t",
    ];

    private static readonly HashSet<string> Builtins =
    [
        "texture", "textureLod", "texelFetch", "textureGrad", "textureSize", "textureLodOffset", "textureGather", "textureQueryLod",
        "mix", "clamp", "dot", "cross", "normalize", "length", "distance", "fma", "floor", "ceil", "fract", "trunc", "round",
        "abs", "min", "max", "pow", "exp2", "log2", "sqrt", "inversesqrt", "sin", "cos", "tan", "atan", "step", "smoothstep",
        "floatBitsToInt", "floatBitsToUint", "intBitsToFloat", "uintBitsToFloat", "bitfieldExtract", "bitfieldInsert",
        "unpackHalf2x16", "packHalf2x16", "isnan", "isinf", "sign", "mod", "reflect", "dFdx", "dFdy", "fwidth",
        "gl_Position", "gl_FragCoord", "gl_VertexID", "gl_InstanceID", "gl_FrontFacing", "gl_PointSize", "gl_FragDepth",
        "gl_GlobalInvocationID", "gl_LocalInvocationID", "gl_WorkGroupID", "barrier", "memoryBarrier", "atomicAdd",
    ];

    private string? _text;
    private string[] _lines = [];
    private Token[][] _tokens = [];
    private int _longestLine;
    private HashSet<string> _symbols = [];

    private static Vector4 ColorOf(TokenKind kind) => kind switch
    {
        TokenKind.Keyword => Theme.Hex(0xC792EA),
        TokenKind.Type => Theme.Hex(0x82AAFF),
        TokenKind.Builtin => Theme.Hex(0x89DDFF),
        TokenKind.Number => Theme.Hex(0xF5B83D),
        TokenKind.Comment => Theme.Hex(0x5F6776),
        TokenKind.Preprocessor => Theme.Hex(0xA78BFA),
        TokenKind.Symbol => Theme.Hex(0x3DCFC2),
        _ => Theme.Hex(0xD5D8DE),
    };

    /// <param name="symbols">Names to highlight as reflection symbols (e.g. sysEmitterStaticUniformBlock).</param>
    public void Draw(string id, string text, IReadOnlySet<string> symbols)
    {
        if (!ReferenceEquals(text, _text))
            Tokenize(text, symbols);

        ImGui.PushFont(Fonts.Mono);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Background);
        ImGui.BeginChild(id, Vector2.Zero, false, ImGuiWindowFlags.HorizontalScrollbar | ImGuiWindowFlags.AlwaysUseWindowPadding);
        ImGui.PopStyleColor();

        float lineH = ImGui.GetTextLineHeight() + Widgets.S(1);
        float charW = ImGui.CalcTextSize("0").X;
        int digits = Math.Max(3, _lines.Length.ToString().Length);
        float gutter = (digits + 2) * charW;
        var dl = ImGui.GetWindowDrawList();

        var windowPos = ImGui.GetWindowPos();
        var origin = ImGui.GetCursorScreenPos(); // already offset by scrolling
        float scrollY = ImGui.GetScrollY();
        float viewH = ImGui.GetWindowHeight();
        int first = Math.Max(0, (int)(scrollY / lineH) - 1);
        int last = Math.Min(_lines.Length, (int)((scrollY + viewH) / lineH) + 2);

        float gutterX = windowPos.X + ImGui.GetStyle().WindowPadding.X;
        var clipMin = new Vector2(gutterX + gutter - charW, windowPos.Y);
        var clipMax = windowPos + ImGui.GetWindowSize();

        for (int i = first; i < last; i++)
        {
            float y = origin.Y + i * lineH;
            string number = (i + 1).ToString().PadLeft(digits);
            dl.AddText(new Vector2(gutterX, y), Theme.U32(Theme.TextFaint), number);

            dl.PushClipRect(clipMin, clipMax, true);
            string line = _lines[i];
            foreach (var t in _tokens[i])
            {
                if (t.Kind == TokenKind.Space)
                    continue;
                dl.AddText(new Vector2(origin.X + gutter + t.Start * charW, y), Theme.U32(ColorOf(t.Kind)), line.Substring(t.Start, t.Length));
            }
            dl.PopClipRect();
        }

        ImGui.SetCursorPos(Vector2.Zero);
        ImGui.Dummy(new Vector2(gutter + (_longestLine + 4) * charW, _lines.Length * lineH + Widgets.S(8)));
        ImGui.EndChild();
        ImGui.PopFont();
    }

    private void Tokenize(string text, IReadOnlySet<string> symbols)
    {
        _text = text;
        _symbols = symbols.ToHashSet(StringComparer.Ordinal);
        _lines = text.Replace("\r", "").Split('\n');
        _tokens = new Token[_lines.Length][];
        _longestLine = 0;
        bool inBlockComment = false;

        for (int li = 0; li < _lines.Length; li++)
        {
            string line = _lines[li];
            _longestLine = Math.Max(_longestLine, line.Length);
            var tokens = new List<Token>();
            int i = 0;

            if (!inBlockComment && line.TrimStart().StartsWith('#'))
            {
                tokens.Add(new Token(0, line.Length, TokenKind.Preprocessor));
                _tokens[li] = tokens.ToArray();
                continue;
            }

            while (i < line.Length)
            {
                if (inBlockComment)
                {
                    int end = line.IndexOf("*/", i, StringComparison.Ordinal);
                    int stop = end < 0 ? line.Length : end + 2;
                    tokens.Add(new Token(i, stop - i, TokenKind.Comment));
                    inBlockComment = end < 0;
                    i = stop;
                    continue;
                }
                char c = line[i];
                if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
                {
                    tokens.Add(new Token(i, line.Length - i, TokenKind.Comment));
                    break;
                }
                if (c == '/' && i + 1 < line.Length && line[i + 1] == '*')
                {
                    inBlockComment = true;
                    continue;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    int start = i;
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                    string word = line[start..i];
                    var kind = _symbols.Contains(word) || (word.StartsWith("sys", StringComparison.Ordinal) && word.Length > 3 && char.IsUpper(word[3]))
                        ? TokenKind.Symbol
                        : Keywords.Contains(word) ? TokenKind.Keyword
                        : Types.Contains(word) ? TokenKind.Type
                        : Builtins.Contains(word) ? TokenKind.Builtin
                        : TokenKind.Plain;
                    tokens.Add(new Token(start, i - start, kind));
                    continue;
                }
                if (char.IsDigit(c) || (c == '.' && i + 1 < line.Length && char.IsDigit(line[i + 1])))
                {
                    int start = i;
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '.')) i++;
                    tokens.Add(new Token(start, i - start, TokenKind.Number));
                    continue;
                }
                int s = i;
                if (char.IsWhiteSpace(c))
                {
                    while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
                    tokens.Add(new Token(s, i - s, TokenKind.Space));
                    continue;
                }
                while (i < line.Length && !char.IsLetterOrDigit(line[i]) && !char.IsWhiteSpace(line[i]) && line[i] != '_' && line[i] != '/'
                       && !(line[i] == '.' && i + 1 < line.Length && char.IsDigit(line[i + 1])))
                    i++;
                if (i == s) i++; // a lone '/' (division)
                tokens.Add(new Token(s, i - s, TokenKind.Plain));
            }
            _tokens[li] = tokens.ToArray();
        }
    }
}
