using System.Numerics;
using ImGuiNET;
using OdysseyParticleStudio.Vfx;
using OdysseyParticleStudio.Vfx.Textures;

namespace OdysseyParticleStudio.UI;

/// <summary>Zoomable texture view with per-channel isolation and mip selection.</summary>
public sealed class TextureViewer(UiContext ctx)
{
    private readonly bool[] _channels = [true, true, true, true];
    private int _mip;
    private float _zoom; // 0 = fit
    private Vector2 _pan;
    private bool _nearest;
    private TextureEntry? _current;

    public void Draw(TextureEntry texture)
    {
        if (!ReferenceEquals(texture, _current))
        {
            _current = texture;
            _mip = 0;
            _zoom = 0;
            _pan = Vector2.Zero;
        }

        DrawToolbar(texture);

        var gpu = ctx.Textures.Get(texture, thumbnail: false, out var error);
        var region = ImGui.GetContentRegionAvail();
        ImGui.InvisibleButton("##texview", Vector2.Max(region, new Vector2(1)));
        bool hovered = ImGui.IsItemHovered();
        bool active = ImGui.IsItemActive();
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, max, Theme.U32(Theme.Background), Widgets.S(6));

        if (gpu == null)
        {
            string msg = error ?? "Decoding…";
            var size = ImGui.CalcTextSize(msg);
            dl.AddText((min + max - size) * 0.5f, Theme.U32(error != null ? Theme.Error : Theme.TextDim), msg);
            return;
        }

        int mipW = TextureDecoder.MipSize(texture.Width, _mip), mipH = TextureDecoder.MipSize(texture.Height, _mip);
        var area = max - min;
        float fit = MathF.Min((area.X - Widgets.S(24)) / mipW, (area.Y - Widgets.S(24)) / mipH);
        float scale = _zoom > 0 ? _zoom : fit;

        if (hovered && ImGui.GetIO().MouseWheel != 0)
        {
            float newScale = Math.Clamp(scale * MathF.Pow(1.15f, ImGui.GetIO().MouseWheel), 0.05f, 64f);
            // Zoom about the cursor.
            var center = (min + max) * 0.5f + _pan;
            var mouse = ImGui.GetIO().MousePos;
            _pan += (mouse - center) * (1 - newScale / scale);
            _zoom = newScale;
            scale = newScale;
        }
        if (active && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            _pan += ImGui.GetIO().MouseDelta;

        var imageSize = new Vector2(mipW, mipH) * scale;
        var imageMin = (min + max - imageSize) * 0.5f + _pan;
        dl.PushClipRect(min, max, true);
        Widgets.Checkerboard(Vector2.Max(imageMin, min), Vector2.Min(imageMin + imageSize, max), Widgets.S(12));
        gpu.SetView(_channels[0], _channels[1], _channels[2], _channels[3], _mip, _nearest || scale >= 3);
        dl.AddImage(gpu.ImGuiId, imageMin, imageMin + imageSize);
        dl.AddRect(imageMin - Vector2.One, imageMin + imageSize + Vector2.One, Theme.U32(Theme.Border));
        dl.PopClipRect();

        string info = $"{mipW}×{mipH}  ·  {scale * 100:0}%";
        var infoSize = ImGui.CalcTextSize(info);
        dl.AddText(max - infoSize - new Vector2(Widgets.S(10), Widgets.S(8)), Theme.U32(Theme.TextDim), info);
    }

    private void DrawToolbar(TextureEntry texture)
    {
        string[] names = ["R", "G", "B", "A"];
        Vector4[] colors = [Theme.Hex(0xF16B6B), Theme.Hex(0x5BD18B), Theme.Hex(0x5B9CF5), Theme.Hex(0xD0D4DC)];
        for (int i = 0; i < 4; i++)
        {
            if (i > 0) ImGui.SameLine(0, Widgets.S(3));
            bool on = _channels[i];
            ImGui.PushStyleColor(ImGuiCol.Button, on ? Theme.WithAlpha(colors[i], 0.30f) : Theme.Frame);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.WithAlpha(colors[i], 0.45f));
            ImGui.PushStyleColor(ImGuiCol.Text, on ? colors[i] : Theme.TextFaint);
            if (ImGui.Button(names[i], new Vector2(Widgets.S(28), 0)))
            {
                // Ctrl-click (or click on the only enabled channel) toggles; a plain click solos the channel.
                if (ImGui.GetIO().KeyCtrl)
                    _channels[i] = !_channels[i];
                else
                {
                    bool solo = _channels[i] && _channels.Count(c => c) == 1;
                    for (int j = 0; j < 4; j++) _channels[j] = solo || j == i;
                }
            }
            ImGui.PopStyleColor(3);
            if (ImGui.IsItemHovered())
                Widgets.Tooltip("Click to solo this channel (click again for all). Ctrl+click to toggle.");
        }

        ImGui.SameLine(0, Widgets.S(16));
        ImGui.SetNextItemWidth(Widgets.S(150));
        ImGui.SliderInt("##mip", ref _mip, 0, texture.MipCount - 1, $"Mip %d / {texture.MipCount - 1}");

        ImGui.SameLine(0, Widgets.S(16));
        if (ImGui.Button("Fit")) { _zoom = 0; _pan = Vector2.Zero; }
        ImGui.SameLine(0, Widgets.S(3));
        if (ImGui.Button("1:1")) { _zoom = 1; _pan = Vector2.Zero; }
        ImGui.SameLine(0, Widgets.S(12));
        ImGui.Checkbox("Nearest", ref _nearest);

        ImGui.SameLine(0, Widgets.S(16));
        Widgets.TextDim($"{texture.Format.Name}  ·  components {string.Join("", texture.ChannelMapping.Select(c => c.ToString()[0]))}");
        if (texture.Format.IsSigned)
        {
            ImGui.SameLine();
            Widgets.Chip("SNORM", Theme.Warning, "Signed texture: negative values display as black (no remap yet).");
        }
    }
}
