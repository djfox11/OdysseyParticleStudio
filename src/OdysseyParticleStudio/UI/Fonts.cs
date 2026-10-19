using System.Runtime.InteropServices;
using ImGuiNET;

namespace OdysseyParticleStudio.UI;

/// <summary>
/// Builds the font atlas from Windows system fonts: Segoe UI (+ Segoe Fluent Icons and Yu Gothic for the
/// Japanese strings in EffectDataBase), Segoe UI Semibold for headings, and Cascadia Mono for shader source.
/// Falls back to Cafe Shader Studio's bundled font when system fonts are missing.
/// </summary>
public static unsafe class Fonts
{
    private static readonly string FontDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

    // ImGui keeps pointers to glyph ranges until the atlas is rebuilt, so they stay pinned for the process lifetime.
    private static readonly ushort[] IconRanges = [0xE700, 0xF8FF, 0];
    private static readonly GCHandle IconRangesHandle = GCHandle.Alloc(IconRanges, GCHandleType.Pinned);

    // Latin-1, general punctuation (› … – ’), arrows (→ ↳), math (≈ ∞ ×), geometric shapes.
    private static readonly ushort[] TextRanges = [0x0020, 0x00FF, 0x0100, 0x017F, 0x2000, 0x206F, 0x2190, 0x21FF, 0x2200, 0x22FF, 0x25A0, 0x25FF, 0];
    private static readonly GCHandle TextRangesHandle = GCHandle.Alloc(TextRanges, GCHandleType.Pinned);

    public static ImFontPtr Regular { get; private set; }
    public static ImFontPtr Semibold { get; private set; }
    public static ImFontPtr Heading { get; private set; }
    public static ImFontPtr Mono { get; private set; }
    public static bool HasIcons { get; private set; }

    public static void Build(float scale)
    {
        var io = ImGui.GetIO();
        io.Fonts.Clear();

        float size = MathF.Round(16f * scale);
        string? regular = Find("segoeui.ttf", "SegUIVar.ttf");
        string? semibold = Find("seguisb.ttf", "segoeuib.ttf") ?? regular;
        string? mono = Find("CascadiaMono.ttf", "consola.ttf");
        string? icons = Find("SegoeIcons.ttf", "segmdl2.ttf");
        string? japanese = Find("YuGothR.ttc", "YuGothM.ttc", "msgothic.ttc");
        string fallback = Path.Combine(AppContext.BaseDirectory, "Lib", "Font.ttf");

        var iconOffset = new System.Numerics.Vector2(0, MathF.Round(3 * scale));

        Regular = AddFont(regular ?? fallback, size);
        HasIcons = icons != null && Merge(icons, size, IconRangesHandle.AddrOfPinnedObject(), iconOffset);
        if (japanese != null)
            Merge(japanese, size, io.Fonts.GetGlyphRangesJapanese(), System.Numerics.Vector2.Zero);

        Semibold = AddFont(semibold ?? fallback, size);
        if (icons != null)
            Merge(icons, size, IconRangesHandle.AddrOfPinnedObject(), iconOffset);

        float headingSize = MathF.Round(21f * scale);
        Heading = AddFont(semibold ?? fallback, headingSize);
        if (icons != null)
            Merge(icons, headingSize, IconRangesHandle.AddrOfPinnedObject(), new System.Numerics.Vector2(0, MathF.Round(4 * scale)));

        Mono = mono != null ? AddFont(mono, MathF.Round(15f * scale)) : io.Fonts.AddFontDefault();

        io.Fonts.Build();
    }

    private static ImFontPtr AddFont(string path, float size)
    {
        var config = ImGuiNative.ImFontConfig_ImFontConfig();
        config->OversampleH = 2;
        config->OversampleV = 2;
        config->PixelSnapH = 1;
        var font = ImGui.GetIO().Fonts.AddFontFromFileTTF(path, size, config, TextRangesHandle.AddrOfPinnedObject());
        ImGuiNative.ImFontConfig_destroy(config);
        return font;
    }

    private static bool Merge(string path, float size, IntPtr ranges, System.Numerics.Vector2 offset)
    {
        var config = ImGuiNative.ImFontConfig_ImFontConfig();
        config->MergeMode = 1;
        config->PixelSnapH = 1;
        config->OversampleH = 1;
        config->OversampleV = 1;
        config->GlyphOffset = offset;
        var font = ImGui.GetIO().Fonts.AddFontFromFileTTF(path, size, config, ranges);
        ImGuiNative.ImFontConfig_destroy(config);
        return font.NativePtr != null;
    }

    private static string? Find(params string[] names) =>
        names.Select(n => Path.Combine(FontDir, n)).FirstOrDefault(File.Exists);
}

/// <summary>Segoe Fluent Icons / MDL2 code points. Each returns "" when the icon font is unavailable.</summary>
public static class Icons
{
    private static string I(char c) => Fonts.HasIcons ? c.ToString() : "";

    public static string Search => I('');
    public static string Folder => I('');
    public static string Settings => I('');
    public static string Refresh => I('');
    public static string Back => I('');
    public static string Forward => I('');
    public static string Photo => I('');
    public static string Code => I('');
    public static string Warning => I('');
    public static string Info => I('');
    public static string Copy => I('');
    public static string Save => I('');
    public static string Contact => I('');
    public static string Link => I('');
    public static string Tag => I('');
    public static string Layers => I('');
    public static string Color => I('');
    public static string View => I('');
    public static string Clear => I('');
    public static string Play => I('');
    public static string Library => I('');
    public static string Globe => I('');

    /// <summary>Icon followed by a space, or nothing when icons are unavailable.</summary>
    public static string With(string icon, string text) => icon.Length == 0 ? text : $"{icon}  {text}";
}
