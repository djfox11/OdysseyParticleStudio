using System.Numerics;
using ImGuiNET;

namespace OdysseyParticleStudio.UI;

public sealed class TreeRow
{
    public required object Item { get; init; }
    public required string Text { get; init; }
    public int Depth { get; init; }
    public bool HasChildren { get; init; }
    public bool Expanded { get; init; }
    public string Icon { get; init; } = "";
    public Vector4 IconColor { get; init; } = Theme.TextDim;
    public Vector4? TextColor { get; init; }
    public string? Right { get; init; }
    public (string Text, Vector4 Color)? Chip { get; init; }
    public string? Tooltip { get; init; }
}

public readonly record struct TreeListResult(object? Clicked, object? Toggled);

/// <summary>A flat, virtualized tree: only rows inside the scroll view are laid out each frame.</summary>
public static class TreeList
{
    public static TreeListResult Draw(string id, IReadOnlyList<TreeRow> rows, object? selected, string highlight, ref int scrollToRow)
    {
        object? clicked = null, toggled = null;
        ImGui.BeginChild(id, Vector2.Zero, false, ImGuiWindowFlags.None);

        float rowH = MathF.Round(ImGui.GetTextLineHeight() + Widgets.S(9));
        float viewH = ImGui.GetWindowHeight();
        if (scrollToRow >= 0)
        {
            float y = scrollToRow * rowH;
            float sy = ImGui.GetScrollY();
            if (y < sy || y + rowH > sy + viewH)
                ImGui.SetScrollY(MathF.Max(0, y - viewH * 0.35f));
            scrollToRow = -1;
        }

        float scrollY = ImGui.GetScrollY();
        int first = Math.Max(0, (int)(scrollY / rowH) - 2);
        int last = Math.Min(rows.Count, (int)((scrollY + viewH) / rowH) + 3);
        var dl = ImGui.GetWindowDrawList();
        float width = ImGui.GetContentRegionAvail().X;
        float lineH = ImGui.GetTextLineHeight();

        for (int i = first; i < last; i++)
        {
            var row = rows[i];
            ImGui.SetCursorPosY(i * rowH);
            var p = ImGui.GetCursorScreenPos();
            bool isSelected = row.Item.Equals(selected);

            ImGui.PushID(i);
            bool pressed = ImGui.InvisibleButton("row", new Vector2(width, rowH));
            bool hovered = ImGui.IsItemHovered();
            bool doubleClicked = hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
            ImGui.PopID();

            var min = p;
            var max = p + new Vector2(width, rowH);
            if (isSelected)
            {
                dl.AddRectFilled(min, max, Theme.U32(Theme.AccentSoft), Widgets.S(5));
                dl.AddRectFilled(min + new Vector2(0, Widgets.S(5)), new Vector2(min.X + Widgets.S(3), max.Y - Widgets.S(5)), Theme.U32(Theme.Accent), Widgets.S(2));
            }
            else if (hovered)
                dl.AddRectFilled(min, max, Theme.U32(Theme.WithAlpha(Theme.Text, 0.05f)), Widgets.S(5));

            float textY = p.Y + (rowH - lineH) * 0.5f;
            float x = p.X + Widgets.S(8) + row.Depth * Widgets.S(16);

            // Expand chevron
            float chevron = Widgets.S(12);
            if (row.HasChildren)
            {
                var c = new Vector2(x + chevron * 0.5f, p.Y + rowH * 0.5f);
                float r = Widgets.S(3.5f);
                uint col = Theme.U32(hovered || isSelected ? Theme.Text : Theme.TextDim);
                if (row.Expanded)
                    dl.AddTriangleFilled(c + new Vector2(-r, -r * 0.6f), c + new Vector2(r, -r * 0.6f), c + new Vector2(0, r * 0.8f), col);
                else
                    dl.AddTriangleFilled(c + new Vector2(-r * 0.6f, -r), c + new Vector2(r * 0.8f, 0), c + new Vector2(-r * 0.6f, r), col);
                float mx = ImGui.GetIO().MousePos.X;
                if ((pressed && mx < x + chevron + Widgets.S(4)) || doubleClicked)
                    toggled = row.Item;
            }
            x += chevron + Widgets.S(4);

            if (row.Icon.Length > 0)
            {
                dl.AddText(new Vector2(x, textY), Theme.U32(row.IconColor), row.Icon);
                x += ImGui.CalcTextSize(row.Icon).X + Widgets.S(6);
            }

            // Right-aligned extras, laid out from the right edge.
            float right = max.X - Widgets.S(8);
            if (row.Right != null)
            {
                float w = ImGui.CalcTextSize(row.Right).X;
                right -= w;
                dl.AddText(new Vector2(right, textY), Theme.U32(Theme.TextFaint), row.Right);
                right -= Widgets.S(8);
            }
            if (row.Chip is { } chip)
            {
                var size = ImGui.CalcTextSize(chip.Text);
                var cMin = new Vector2(right - size.X - Widgets.S(10), textY - Widgets.S(1));
                var cMax = new Vector2(right, textY + size.Y + Widgets.S(1));
                dl.AddRectFilled(cMin, cMax, Theme.U32(Theme.WithAlpha(chip.Color, 0.16f)), Widgets.S(4));
                dl.AddText(cMin + new Vector2(Widgets.S(5), Widgets.S(1)), Theme.U32(chip.Color), chip.Text);
                right = cMin.X - Widgets.S(6);
            }

            // Name, clipped before the right-hand extras, with the search match highlighted.
            dl.PushClipRect(new Vector2(x, p.Y), new Vector2(MathF.Max(x, right), max.Y), true);
            if (highlight.Length > 0)
            {
                int at = row.Text.IndexOf(highlight, StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    float hx = x + ImGui.CalcTextSize(row.Text[..at]).X;
                    float hw = ImGui.CalcTextSize(row.Text.Substring(at, highlight.Length)).X;
                    dl.AddRectFilled(new Vector2(hx - 1, textY), new Vector2(hx + hw + 1, textY + lineH), Theme.U32(Theme.WithAlpha(Theme.Gold, 0.28f)), Widgets.S(2));
                }
            }
            dl.AddText(new Vector2(x, textY), Theme.U32(row.TextColor ?? (isSelected ? Theme.Text : Theme.WithAlpha(Theme.Text, 0.92f))), row.Text);
            dl.PopClipRect();

            if (hovered && row.Tooltip != null)
                Widgets.Tooltip(row.Tooltip);
            if (pressed && toggled == null)
                clicked = row.Item;
        }

        ImGui.SetCursorPosY(rows.Count * rowH);
        ImGui.Dummy(new Vector2(1, 1));
        ImGui.EndChild();
        return new TreeListResult(clicked, toggled);
    }
}
