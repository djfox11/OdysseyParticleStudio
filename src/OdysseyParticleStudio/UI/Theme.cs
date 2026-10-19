using System.Numerics;
using ImGuiNET;

namespace OdysseyParticleStudio.UI;

/// <summary>
/// A dark slate theme with Odyssey red as the accent and Power Moon gold for highlights.
/// Sizes are set absolutely (not with ScaleAllSizes) so the theme can be re-applied at a new UI scale.
/// </summary>
public static class Theme
{
    public static readonly Vector4 Background = Hex(0x111318);
    public static readonly Vector4 Panel = Hex(0x171A20);
    public static readonly Vector4 PanelRaised = Hex(0x1E222A);
    public static readonly Vector4 Frame = Hex(0x262B35);
    public static readonly Vector4 FrameHover = Hex(0x2F3542);
    public static readonly Vector4 FrameActive = Hex(0x384050);
    public static readonly Vector4 Border = Hex(0x2A2F3A);
    public static readonly Vector4 Text = Hex(0xE7E9EE);
    public static readonly Vector4 TextDim = Hex(0x8C94A3);
    public static readonly Vector4 TextFaint = Hex(0x5F6776);

    public static readonly Vector4 Accent = Hex(0xE5484D);
    public static readonly Vector4 AccentHover = Hex(0xF0585D);
    public static readonly Vector4 AccentSoft = WithAlpha(Accent, 0.22f);
    public static readonly Vector4 AccentSofter = WithAlpha(Accent, 0.12f);
    public static readonly Vector4 Gold = Hex(0xF5B83D);
    public static readonly Vector4 Teal = Hex(0x3DCFC2);
    public static readonly Vector4 Blue = Hex(0x5B9CF5);
    public static readonly Vector4 Violet = Hex(0xA78BFA);
    public static readonly Vector4 Green = Hex(0x5BD18B);
    public static readonly Vector4 Warning = Hex(0xF59E3D);
    /// <summary>Missing / failed items. Orange rather than red so it never reads as the (red) emitter-set accent.</summary>
    public static readonly Vector4 Error = Hex(0xFF8A4C);

    public static void Apply(float scale)
    {
        var style = ImGui.GetStyle();
        style.WindowPadding = new Vector2(12, 10) * scale;
        style.FramePadding = new Vector2(8, 5) * scale;
        style.CellPadding = new Vector2(6, 4) * scale;
        style.ItemSpacing = new Vector2(8, 6) * scale;
        style.ItemInnerSpacing = new Vector2(6, 4) * scale;
        style.TouchExtraPadding = Vector2.Zero;
        style.IndentSpacing = 16 * scale;
        style.ScrollbarSize = 12 * scale;
        style.GrabMinSize = 10 * scale;
        style.WindowBorderSize = 0;
        style.ChildBorderSize = 1;
        style.PopupBorderSize = 1;
        style.FrameBorderSize = 0;
        style.TabBorderSize = 0;
        style.WindowRounding = 0;
        style.ChildRounding = 6 * scale;
        style.FrameRounding = 5 * scale;
        style.PopupRounding = 6 * scale;
        style.ScrollbarRounding = 6 * scale;
        style.GrabRounding = 4 * scale;
        style.TabRounding = 5 * scale;
        style.WindowTitleAlign = new Vector2(0, 0.5f);
        style.WindowMenuButtonPosition = ImGuiDir.None;
        style.SelectableTextAlign = new Vector2(0, 0.5f);
        style.DisplaySafeAreaPadding = Vector2.Zero;

        var c = style.Colors;
        c[(int)ImGuiCol.Text] = Text;
        c[(int)ImGuiCol.TextDisabled] = TextFaint;
        c[(int)ImGuiCol.WindowBg] = Panel;
        c[(int)ImGuiCol.ChildBg] = new Vector4(0, 0, 0, 0);
        c[(int)ImGuiCol.PopupBg] = PanelRaised;
        c[(int)ImGuiCol.Border] = Border;
        c[(int)ImGuiCol.BorderShadow] = new Vector4(0, 0, 0, 0);
        c[(int)ImGuiCol.FrameBg] = Frame;
        c[(int)ImGuiCol.FrameBgHovered] = FrameHover;
        c[(int)ImGuiCol.FrameBgActive] = FrameActive;
        c[(int)ImGuiCol.TitleBg] = Panel;
        c[(int)ImGuiCol.TitleBgActive] = Panel;
        c[(int)ImGuiCol.TitleBgCollapsed] = Panel;
        c[(int)ImGuiCol.MenuBarBg] = Background;
        c[(int)ImGuiCol.ScrollbarBg] = new Vector4(0, 0, 0, 0);
        c[(int)ImGuiCol.ScrollbarGrab] = Frame;
        c[(int)ImGuiCol.ScrollbarGrabHovered] = FrameHover;
        c[(int)ImGuiCol.ScrollbarGrabActive] = FrameActive;
        c[(int)ImGuiCol.CheckMark] = Accent;
        c[(int)ImGuiCol.SliderGrab] = TextFaint;
        c[(int)ImGuiCol.SliderGrabActive] = Accent;
        c[(int)ImGuiCol.Button] = Frame;
        c[(int)ImGuiCol.ButtonHovered] = FrameHover;
        c[(int)ImGuiCol.ButtonActive] = FrameActive;
        c[(int)ImGuiCol.Header] = AccentSoft;
        c[(int)ImGuiCol.HeaderHovered] = WithAlpha(Text, 0.06f);
        c[(int)ImGuiCol.HeaderActive] = WithAlpha(Accent, 0.30f);
        c[(int)ImGuiCol.Separator] = Border;
        c[(int)ImGuiCol.SeparatorHovered] = Accent;
        c[(int)ImGuiCol.SeparatorActive] = AccentHover;
        c[(int)ImGuiCol.ResizeGrip] = new Vector4(0, 0, 0, 0);
        c[(int)ImGuiCol.ResizeGripHovered] = AccentSoft;
        c[(int)ImGuiCol.ResizeGripActive] = Accent;
        c[(int)ImGuiCol.Tab] = new Vector4(0, 0, 0, 0);
        c[(int)ImGuiCol.TabHovered] = FrameHover;
        c[(int)ImGuiCol.TabActive] = Frame;
        c[(int)ImGuiCol.TabUnfocused] = new Vector4(0, 0, 0, 0);
        c[(int)ImGuiCol.TabUnfocusedActive] = Frame;
        c[(int)ImGuiCol.DockingPreview] = AccentSoft;
        c[(int)ImGuiCol.DockingEmptyBg] = Background;
        c[(int)ImGuiCol.PlotLines] = Gold;
        c[(int)ImGuiCol.PlotLinesHovered] = AccentHover;
        c[(int)ImGuiCol.PlotHistogram] = Gold;
        c[(int)ImGuiCol.PlotHistogramHovered] = AccentHover;
        c[(int)ImGuiCol.TextSelectedBg] = WithAlpha(Blue, 0.35f);
        c[(int)ImGuiCol.DragDropTarget] = Gold;
        c[(int)ImGuiCol.NavHighlight] = Accent;
        c[(int)ImGuiCol.NavWindowingHighlight] = Accent;
        c[(int)ImGuiCol.NavWindowingDimBg] = new Vector4(0, 0, 0, 0.5f);
        c[(int)ImGuiCol.ModalWindowDimBg] = new Vector4(0, 0, 0, 0.55f);
    }

    public static uint U32(Vector4 color) => ImGui.ColorConvertFloat4ToU32(color);

    public static Vector4 WithAlpha(Vector4 color, float alpha) => new(color.X, color.Y, color.Z, alpha);

    public static Vector4 Hex(uint rgb) => new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
}
