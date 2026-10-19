using System.Numerics;
using ImGuiNET;

namespace OdysseyParticleStudio.UI;

/// <summary>Small reusable ImGui building blocks used across panels.</summary>
public static class Widgets
{
    public static float Scale { get; set; } = 1f;

    /// <summary>OPS_EXPAND_ALL=1 opens every collapsible section by default (useful for scripted screenshots).</summary>
    public static readonly bool ExpandAll = Environment.GetEnvironmentVariable("OPS_EXPAND_ALL") == "1";

    public static ImGuiTreeNodeFlags TreeFlags(bool defaultOpen = false) =>
        ImGuiTreeNodeFlags.SpanAvailWidth | (defaultOpen || ExpandAll ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);

    public static float S(float value) => value * Scale;

    public static void TextDim(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextDim);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    public static void TextColored(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    public static void TextWrappedDim(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextDim);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    /// <summary>A panel title row with an optional dim subtitle on the right, followed by a hairline.</summary>
    public static void PanelHeader(string icon, string title, string? subtitle = null)
    {
        ImGui.PushFont(Fonts.Semibold);
        TextColored(Theme.Text, Icons.With(icon, title));
        ImGui.PopFont();
        if (subtitle != null)
        {
            float w = ImGui.CalcTextSize(subtitle).X;
            ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - w);
            TextDim(subtitle);
        }
        Hairline();
    }

    public static void Hairline()
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        float x0 = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMin().X;
        float x1 = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        dl.AddLine(new Vector2(x0, p.Y), new Vector2(x1, p.Y), Theme.U32(Theme.Border));
        ImGui.Dummy(new Vector2(0, S(4)));
    }

    /// <summary>Small caps-style section label.</summary>
    public static void SectionLabel(string text)
    {
        ImGui.Dummy(new Vector2(0, S(2)));
        ImGui.PushFont(Fonts.Semibold);
        TextColored(Theme.TextDim, text.ToUpperInvariant());
        ImGui.PopFont();
    }

    public static bool SearchBox(string id, ref string text, string hint, float width = -1)
    {
        ImGui.SetNextItemWidth(width);
        bool changed = ImGuiExt.InputTextWithHint(id, Icons.With(Icons.Search, hint), ref text, 256);
        if (text.Length > 0)
        {
            ImGui.SameLine(0, S(4));
            if (IconButton(Icons.Clear.Length > 0 ? Icons.Clear : "x", "Clear search", true, id + "_clear"))
            {
                text = "";
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>An inline rounded tag (e.g. "PATCH", "child", "BC4").</summary>
    public static void Chip(string text, Vector4 color, string? tooltip = null)
    {
        var size = ImGui.CalcTextSize(text);
        var pad = new Vector2(S(6), S(1));
        var p = ImGui.GetCursorScreenPos();
        float lineH = ImGui.GetTextLineHeight();
        var min = new Vector2(p.X, p.Y + (lineH - size.Y) * 0.5f - pad.Y);
        var max = min + size + pad * 2;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, max, Theme.U32(Theme.WithAlpha(color, 0.16f)), S(4));
        dl.AddRect(min, max, Theme.U32(Theme.WithAlpha(color, 0.35f)), S(4));
        dl.AddText(min + pad, Theme.U32(color), text);
        ImGui.Dummy(new Vector2(size.X + pad.X * 2, lineH));
        if (tooltip != null && ImGui.IsItemHovered())
            Tooltip(tooltip);
    }

    public static void Tooltip(string text)
    {
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(S(380));
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    /// <summary>Clickable text that underlines on hover. Returns true when clicked.</summary>
    public static bool Link(string text, Vector4? color = null, string? tooltip = null)
    {
        var c = color ?? Theme.Blue;
        ImGui.PushStyleColor(ImGuiCol.Text, c);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
        bool hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            ImGui.GetWindowDrawList().AddLine(new Vector2(min.X, max.Y), max, Theme.U32(c));
            if (tooltip != null)
                Tooltip(tooltip);
        }
        return hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
    }

    public static bool IconButton(string icon, string tooltip, bool enabled = true, string? id = null)
    {
        if (!enabled)
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.35f);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0, 0, 0, 0));
        bool clicked = ImGui.Button($"{icon}##{id ?? tooltip}") && enabled;
        ImGui.PopStyleColor();
        if (!enabled)
            ImGui.PopStyleVar();
        if (ImGui.IsItemHovered())
            Tooltip(tooltip);
        return clicked;
    }

    /// <summary>A "key   value" row with the value starting at a fixed column.</summary>
    public static void KeyValue(string key, string value, float column, Vector4? valueColor = null)
    {
        TextDim(key);
        ImGui.SameLine(column);
        if (valueColor is { } c)
            TextColored(c, value);
        else
            ImGui.TextUnformatted(value);
    }

    /// <summary>A key with a free-form value drawn by the caller, aligned like <see cref="KeyValue"/>.</summary>
    public static void Key(string key, float column)
    {
        TextDim(key);
        ImGui.SameLine(column);
    }

    public static void ColorSwatch(string id, Vector4 color, float size = 14)
    {
        var display = new Vector4(Math.Clamp(color.X, 0, 1), Math.Clamp(color.Y, 0, 1), Math.Clamp(color.Z, 0, 1), Math.Clamp(color.W, 0, 1));
        ImGui.ColorButton(id, display, ImGuiColorEditFlags.AlphaPreviewHalf | ImGuiColorEditFlags.NoTooltip, new Vector2(S(size * 1.6f), S(size)));
        if (ImGui.IsItemHovered())
            Tooltip($"R {color.X:0.###}  G {color.Y:0.###}  B {color.Z:0.###}  A {color.W:0.###}");
    }

    /// <summary>Draws a rotating arc; call every frame while something is loading.</summary>
    public static void Spinner(float radius, Vector4 color)
    {
        radius = S(radius);
        var p = ImGui.GetCursorScreenPos();
        var center = p + new Vector2(radius, radius);
        float t = (float)ImGui.GetTime() * 4.5f;
        var dl = ImGui.GetWindowDrawList();
        dl.PathClear();
        const int segments = 24;
        for (int i = 0; i <= segments; i++)
        {
            float a = t + i / (float)segments * MathF.PI * 1.4f;
            dl.PathLineTo(center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius);
        }
        dl.PathStroke(Theme.U32(color), false, S(2.5f));
        ImGui.Dummy(new Vector2(radius * 2, radius * 2));
    }

    /// <summary>Checkerboard behind transparent images.</summary>
    public static void Checkerboard(Vector2 min, Vector2 max, float cell)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(min, max, true);
        dl.AddRectFilled(min, max, Theme.U32(Theme.Hex(0x2A2E36)));
        uint light = Theme.U32(Theme.Hex(0x353A44));
        cell = MathF.Max(2, cell);
        int cols = (int)MathF.Ceiling((max.X - min.X) / cell), rows = (int)MathF.Ceiling((max.Y - min.Y) / cell);
        for (int y = 0; y < rows; y++)
            for (int x = y & 1; x < cols; x += 2)
                dl.AddRectFilled(min + new Vector2(x * cell, y * cell), min + new Vector2((x + 1) * cell, (y + 1) * cell), light);
        dl.PopClipRect();
    }

    /// <summary>Fits an image of the given size into a box, preserving aspect ratio.</summary>
    public static Vector2 Fit(float width, float height, Vector2 box)
    {
        float scale = MathF.Min(box.X / MathF.Max(width, 1), box.Y / MathF.Max(height, 1));
        return new Vector2(width * scale, height * scale);
    }

    /// <summary>Begins a rounded card-like child region with the panel colour.</summary>
    public static bool BeginCard(string id, Vector2 size, bool scroll = true)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.PanelRaised);
        var flags = ImGuiWindowFlags.AlwaysUseWindowPadding | (scroll ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        bool open = ImGui.BeginChild(id, size, false, flags);
        ImGui.PopStyleColor();
        return open;
    }
}
