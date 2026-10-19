using EffectLibrary;
using System.Numerics;
using ImGuiNET;
using EffectLibrary.EFT2;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Smo.Actors;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.UI;

/// <summary>Center panel: context-dependent tabs for the selection (overview, textures, shader, primitive).</summary>
public sealed class WorkspacePanel
{
    private readonly UiContext _ctx;
    private readonly TextureViewer _textureViewer;
    private readonly ShaderViewer _shaderViewer;
    private readonly PrimitiveViewer _primitiveViewer;
    private readonly PreviewPanel _preview;
    private readonly ActorPanel _actor;
    private readonly Dictionary<string, bool> _hasModel = new(StringComparer.Ordinal);
    private int _effectResource;
    private readonly Dictionary<Type, string> _lastTab = new();
    private string? _forceTab;
    private int _textureSlot;
    private int _primitiveChoice;
    private int _selectionVersion = -1;

    public WorkspacePanel(UiContext ctx)
    {
        _ctx = ctx;
        _textureViewer = new TextureViewer(ctx);
        _shaderViewer = new ShaderViewer(ctx);
        _primitiveViewer = new PrimitiveViewer(ctx);
        _preview = new PreviewPanel(ctx);
        _actor = new ActorPanel(ctx);
    }

    public PreviewPanel Preview => _preview;
    public ActorPanel Actor => _actor;

    /// <summary>Requests a tab by name ("Overview", "Textures", "Shader", "Primitive", "Texture").</summary>
    public void ShowTab(string name) => _forceTab = name;

    public void Draw()
    {
        var selected = _ctx.State.Selected;
        if (_ctx.State.SelectionVersion != _selectionVersion)
        {
            _selectionVersion = _ctx.State.SelectionVersion;
            _textureSlot = 0;
            _primitiveChoice = 0;
            _effectResource = 0;
        }

        if (selected == null)
        {
            Widgets.PanelHeader(Icons.View, "Workspace");
            DrawDashboard();
            return;
        }

        var tabs = TabsFor(selected);
        string title = $"{ItemInfo.Label(selected)}";
        Widgets.PanelHeader(ItemInfo.Icon(selected), title, ItemInfo.Kind(selected));

        string last = _lastTab.GetValueOrDefault(selected.GetType(), tabs[0]);
        int current = Math.Max(0, tabs.IndexOf(last));
        int? force = _forceTab != null && tabs.Contains(_forceTab) ? tabs.IndexOf(_forceTab) : null;
        _forceTab = null;
        int active = ImGuiExt.Tabs("workspace_tabs", tabs.Select(t => $"{t}##ws{t}").ToList(), current, force);
        _lastTab[selected.GetType()] = tabs[active];

        ImGui.BeginChild("workspace_content", Vector2.Zero, false, tabs[active] is "Shader" or "Texture" or "Primitive" or "Textures" or "Preview" ? ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None);
        switch (selected, tabs[active])
        {
            case (EmitterSetNode set, "Preview"): _preview.Draw(set, null); break;
            case (EmitterNode emitter, "Preview"): _preview.Draw(emitter.Set, emitter); break;
            case (ActorEffect effect, "Preview"): DrawEffectPreview(effect); break;
            case (EmitterSetNode set, "Overview"): DrawSetOverview(set); break;
            case (EmitterSetNode set, "Textures"): DrawTextureStrip(set.AllEmitters.SelectMany(e => e.UsedSamplers()).Select(s => s.Texture).OfType<TextureEntry>().Distinct().ToList()); break;
            case (EmitterNode emitter, "Overview"): DrawEmitterOverview(emitter); break;
            case (EmitterNode emitter, "Textures"): DrawEmitterTextures(emitter); break;
            case (EmitterNode emitter, "Shader"): _shaderViewer.Draw(emitter); break;
            case (EmitterNode emitter, "Primitive"): DrawEmitterPrimitive(emitter); break;
            case (TextureEntry texture, _): _textureViewer.Draw(texture); break;
            case (PrimitiveEntry primitive, _): _primitiveViewer.Draw(primitive); break;
            case (ActorEffectTable actor, "Actor"): _actor.Draw(actor, null); break;
            case (ActorEffect effect, "On actor"): _actor.Draw(effect.Owner, effect); break;
            case (ActorEffectTable actor, _): DrawActorOverview(actor); break;
            case (ActorEffect effect, _): DrawEffectOverview(effect); break;
        }
        ImGui.EndChild();
    }

    /// <summary>Whether an effect table has a model to preview it on (cached; it's a file check).</summary>
    private bool HasModel(ActorEffectTable table)
    {
        if (!_hasModel.TryGetValue(table.ActorName, out bool has))
            _hasModel[table.ActorName] = has = ActorLoader.FindArchive(_ctx.Catalog.RomFs, table.ActorName) != null;
        return has;
    }

    private List<string> TabsFor(object item) => item switch
    {
        ActorEffectTable table when HasModel(table) => ["Actor", "Overview"],
        ActorEffect effect when HasModel(effect.Owner) => ["Preview", "On actor", "Overview"],
        EmitterSetNode => ["Preview", "Overview", "Textures"],
        EmitterNode e => e.ParticlePrimitive != null || e.VolumePrimitive != null
            ? ["Preview", "Overview", "Textures", "Shader", "Primitive"]
            : ["Preview", "Overview", "Textures", "Shader"],
        ActorEffect => ["Preview", "Overview"],
        TextureEntry => ["Texture"],
        PrimitiveEntry => ["Primitive"],
        _ => ["Overview"],
    };

    // ---- Dashboard ----

    private void DrawDashboard()
    {
        var c = _ctx.Catalog;
        ImGui.PushFont(Fonts.Heading);
        ImGui.TextUnformatted("Super Mario Odyssey effects");
        ImGui.PopFont();
        Widgets.TextDim($"{c.RomFs.Root}  ·  VFXB v{c.Base.VfxVersion}  ·  loaded in {c.LoadTime.TotalSeconds:0.0}s");
        ImGui.Dummy(new Vector2(0, Widgets.S(6)));

        string Pair(int a, int? b) => b is { } p ? $"{a:N0} + {p:N0}" : $"{a:N0}";
        var tiles = new (string Label, string Value, Vector4 Color, string Hint)[]
        {
            ("Emitter sets", Pair(c.Base.EmitterSets.Count, c.Patch?.EmitterSets.Count), Theme.Accent, "base + patch"),
            ("Emitters", Pair(c.Base.EmitterCount, c.Patch?.EmitterCount), Theme.Teal, "including child emitters"),
            ("Textures", Pair(c.Base.Textures.Count, c.Patch?.Textures.Count), Theme.Gold, "BNTX"),
            ("Primitives", Pair(c.Base.Primitives.Count, c.Patch?.Primitives.Count), Theme.Blue, "G3PR + PRIM"),
            ("Shader variations", Pair(c.Base.ShaderVariationCount, c.Patch?.ShaderVariationCount), Theme.Violet, $"+ {c.Base.ComputeShaderVariationCount + (c.Patch?.ComputeShaderVariationCount ?? 0)} compute"),
            ("Actors", $"{c.Database.Actors.Count:N0}", Theme.Green, $"{c.Database.Actors.Sum(a => a.Effects.Count):N0} effects"),
        };
        DrawTiles(tiles);

        ImGui.Dummy(new Vector2(0, Widgets.S(8)));
        float half = (ImGui.GetContentRegionAvail().X - Widgets.S(10)) / 2;
        float listH = MathF.Max(Widgets.S(200), ImGui.GetContentRegionAvail().Y - Widgets.S(4));

        if (Widgets.BeginCard("overrides", new Vector2(half, listH)))
        {
            Widgets.SectionLabel($"Patch overrides ({c.SetsInBothFiles.Count})");
            Widgets.TextWrappedDim("Emitter sets defined in both EffectPtcl and EffectPtclPatch. The patch copy is assumed to win.");
            ImGui.Dummy(new Vector2(0, Widgets.S(4)));
            foreach (var name in c.SetsInBothFiles)
            {
                var set = c.FindEmitterSets(name)[0];
                if (Widgets.Link(name, Theme.Gold))
                    _ctx.Select(set);
            }
        }
        ImGui.EndChild();
        ImGui.SameLine(0, Widgets.S(10));
        if (Widgets.BeginCard("unresolved", new Vector2(half, listH)))
        {
            var missing = c.UnresolvedReferences.GroupBy(u => u.Reference.ResourceName).OrderBy(g => g.Key).ToList();
            Widgets.SectionLabel($"Unresolved references ({missing.Count})");
            Widgets.TextWrappedDim("Resource names used in EffectDataBase that neither ptcl file defines (likely unused or loaded elsewhere).");
            ImGui.Dummy(new Vector2(0, Widgets.S(4)));
            foreach (var group in missing)
            {
                var first = group.First();
                if (Widgets.Link(group.Key, Theme.Error, $"Used by {string.Join(", ", group.Select(u => u.Effect.ToString()).Distinct().Take(6))}"))
                    _ctx.Select(first.Effect);
                ImGui.SameLine();
                Widgets.TextDim($"{group.Count()}×");
            }
        }
        ImGui.EndChild();
    }

    private static void DrawTiles((string Label, string Value, Vector4 Color, string Hint)[] tiles)
    {
        float avail = ImGui.GetContentRegionAvail().X;
        float gap = Widgets.S(10);
        int maxPerRow = Math.Clamp((int)((avail + gap) / Widgets.S(170)), 1, tiles.Length);
        int rows = (tiles.Length + maxPerRow - 1) / maxPerRow;
        int perRow = (tiles.Length + rows - 1) / rows; // balance rows, e.g. 3 + 3 rather than 4 + 2
        float w = (avail - gap * (perRow - 1)) / perRow;
        float h = Widgets.S(84);
        for (int i = 0; i < tiles.Length; i++)
        {
            if (i % perRow != 0) ImGui.SameLine(0, gap);
            var t = tiles[i];
            if (Widgets.BeginCard($"tile{i}", new Vector2(w, h), scroll: false))
            {
                var p = ImGui.GetWindowPos();
                ImGui.GetWindowDrawList().AddRectFilled(p, p + new Vector2(Widgets.S(3), h), Theme.U32(t.Color), Widgets.S(6), ImDrawCornerFlags.Left);
                Widgets.TextDim(t.Label);
                ImGui.PushFont(Fonts.Heading);
                Widgets.TextColored(Theme.Text, t.Value);
                ImGui.PopFont();
                Widgets.TextColored(Theme.TextFaint, t.Hint);
            }
            ImGui.EndChild();
        }
    }

    // ---- Emitter set ----

    private void DrawSetOverview(EmitterSetNode set)
    {
        var usages = _ctx.Catalog.GetUsages(set.Name);
        Widgets.TextDim($"{set.AllEmitters.Count} emitters · {ItemInfo.SourceLabel(set.Resource)} · used by {usages.Select(u => u.Effect.Owner).Distinct().Count()} actors");
        ImGui.Dummy(new Vector2(0, Widgets.S(4)));
        DrawEmitterCards(set.AllEmitters);
    }

    private void DrawEmitterCards(IReadOnlyList<EmitterNode> emitters)
    {
        float avail = ImGui.GetContentRegionAvail().X;
        float gap = Widgets.S(10);
        int perRow = Math.Max(1, (int)((avail + gap) / Widgets.S(300)));
        float w = (avail - gap * (perRow - 1)) / perRow;
        float h = Widgets.S(150);

        for (int i = 0; i < emitters.Count; i++)
        {
            if (i % perRow != 0) ImGui.SameLine(0, gap);
            var e = emitters[i];
            ImGui.PushID(i);
            if (Widgets.BeginCard("card", new Vector2(w, h), scroll: false))
            {
                var start = ImGui.GetCursorScreenPos();
                var windowPos = ImGui.GetWindowPos();
                bool hovered = ImGui.IsWindowHovered();
                if (hovered)
                    ImGui.GetWindowDrawList().AddRect(windowPos, windowPos + new Vector2(w, h), Theme.U32(Theme.WithAlpha(ItemInfo.Accent(e), 0.6f)), Widgets.S(6));

                ImGui.PushFont(Fonts.Semibold);
                Widgets.TextColored(ItemInfo.Accent(e), e.Name);
                ImGui.PopFont();
                var d = e.Data;
                Widgets.TextDim($"life {d.ParticleData.Life} · rate {PropertyGrid.FormatFloat(d.Emission.Rate)} · scale {PropertyGrid.FormatFloat(d.ParticleScale.ScaleX)}");
                Widgets.TextDim($"shader #{d.ShaderReferences.ShaderIndex} · bb {d.ParticleData.BillboardType} · {e.SubSections.Count} sub-sections");

                // Colour summary
                DrawColorBar(d, w - Widgets.S(24), Widgets.S(10));
                ImGui.Dummy(new Vector2(0, Widgets.S(2)));

                // Texture thumbnails
                float thumb = Widgets.S(42);
                int n = 0;
                foreach (var (_, _, tex) in e.UsedSamplers())
                {
                    if (tex == null) continue;
                    if (n++ > 0) ImGui.SameLine(0, Widgets.S(6));
                    DrawThumb(tex, thumb);
                }
                if (e.ParticlePrimitive is { } prim)
                {
                    if (n > 0) ImGui.SameLine(0, Widgets.S(10));
                    Widgets.Chip(prim.Name, Theme.Blue, "Particle mesh");
                }

                if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    _ctx.Select(e);
            }
            ImGui.EndChild();
            ImGui.PopID();
        }
    }

    /// <summary>Colour 0 × alpha 0 over particle life, from the 8-key tables when animated.</summary>
    private static void DrawColorBar(EmitterData d, float width, float height)
    {
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var s = d.EmitterStatic;
        var baseColor = new Vector3(d.ParticleColor.Color0R, d.ParticleColor.Color0G, d.ParticleColor.Color0B);
        bool colorAnim = d.ParticleColor.Color0Type == ColorType.Animated8Key && s.NumColor0Keys > 0;
        bool alphaAnim = d.ParticleColor.Alpha0Type == ColorType.Animated8Key && s.NumAlpha0Keys > 0;
        Widgets.Checkerboard(p, p + new Vector2(width, height), height / 2);
        const int steps = 24;
        for (int i = 0; i < steps; i++)
        {
            float t = (i + 0.5f) / steps;
            var c = colorAnim ? PropertyGrid.Sample(s.Color0, (int)s.NumColor0Keys, t) : baseColor;
            float a = alphaAnim ? PropertyGrid.Sample(s.Alpha0, (int)s.NumAlpha0Keys, t).X : d.ParticleColor.Alpha0;
            var col = new Vector4(Vector3.Clamp(c, Vector3.Zero, Vector3.One), Math.Clamp(a, 0, 1));
            dl.AddRectFilled(p + new Vector2(i * width / steps, 0), p + new Vector2((i + 1) * width / steps + 0.5f, height), Theme.U32(col));
        }
        dl.AddRect(p, p + new Vector2(width, height), Theme.U32(Theme.Border), Widgets.S(2));
        ImGui.Dummy(new Vector2(width, height));
        if (ImGui.IsItemHovered())
            Widgets.Tooltip($"Colour 0 × alpha 0 over particle life ({(colorAnim ? "animated" : "constant")} colour, {(alphaAnim ? "animated" : "constant")} alpha)");
    }

    private void DrawThumb(TextureEntry tex, float size)
    {
        var p = ImGui.GetCursorScreenPos();
        Widgets.Checkerboard(p, p + new Vector2(size), size / 6);
        var gpu = _ctx.Textures.Get(tex, thumbnail: true);
        if (gpu != null)
        {
            var fit = Widgets.Fit(tex.Width, tex.Height, new Vector2(size));
            ImGui.GetWindowDrawList().AddImage(gpu.ImGuiId, p + (new Vector2(size) - fit) * 0.5f, p + (new Vector2(size) + fit) * 0.5f);
        }
        ImGui.Dummy(new Vector2(size));
        if (ImGui.IsItemHovered())
            Widgets.Tooltip($"{tex.Name}\n{tex.Width}×{tex.Height} · {tex.Format.Name}");
    }

    private void DrawTextureStrip(IReadOnlyList<TextureEntry> textures)
    {
        ImGui.BeginChild("strip", Vector2.Zero, false);
        float size = Widgets.S(128);
        float avail = ImGui.GetContentRegionAvail().X;
        float gap = Widgets.S(10);
        int perRow = Math.Max(1, (int)((avail + gap) / (size + gap)));
        for (int i = 0; i < textures.Count; i++)
        {
            if (i % perRow != 0) ImGui.SameLine(0, gap);
            var tex = textures[i];
            ImGui.BeginGroup();
            DrawThumb(tex, size);
            bool clicked = ImGui.IsItemClicked();
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + size);
            Widgets.TextDim(tex.Name);
            ImGui.PopTextWrapPos();
            ImGui.EndGroup();
            if (clicked)
                _ctx.Select(tex);
        }
        if (textures.Count == 0)
            Widgets.TextDim("No textures.");
        ImGui.EndChild();
    }

    // ---- Emitter ----

    private void DrawEmitterOverview(EmitterNode emitter)
    {
        var d = emitter.Data;
        var s = d.EmitterStatic;
        float avail = ImGui.GetContentRegionAvail().X;
        float gap = Widgets.S(10);
        float half = (avail - gap) / 2;

        // Lifecycle
        float lifecycleH = ImGui.GetTextLineHeightWithSpacing() * 2 + 3 * (Widgets.S(16) + Widgets.S(8)) + Widgets.S(26);
        if (Widgets.BeginCard("lifecycle", new Vector2(avail, lifecycleH), scroll: false))
        {
            Widgets.SectionLabel("Lifecycle");
            DrawTimeline(d, ImGui.GetContentRegionAvail().X);
        }
        ImGui.EndChild();

        // Colour / alpha
        if (Widgets.BeginCard("colour", new Vector2(half, Widgets.S(190)), scroll: false))
        {
            Widgets.SectionLabel("Colour & alpha over life");
            float w = ImGui.GetContentRegionAvail().X;
            DrawColorRow("Colour 0", d.ParticleColor.Color0Type, s.Color0, (int)s.NumColor0Keys, new Vector3(d.ParticleColor.Color0R, d.ParticleColor.Color0G, d.ParticleColor.Color0B), w);
            DrawAlphaRow("Alpha 0", d.ParticleColor.Alpha0Type, s.Alpha0, (int)s.NumAlpha0Keys, d.ParticleColor.Alpha0, w);
            DrawColorRow("Colour 1", d.ParticleColor.Color1Type, s.Color1, (int)s.NumColor1Keys, new Vector3(d.ParticleColor.Color1R, d.ParticleColor.Color1G, d.ParticleColor.Color1B), w);
            DrawAlphaRow("Alpha 1", d.ParticleColor.Alpha1Type, s.Alpha1, (int)s.NumAlpha1Keys, d.ParticleColor.Alpha1, w);
        }
        ImGui.EndChild();
        ImGui.SameLine(0, gap);
        if (Widgets.BeginCard("scale", new Vector2(half, Widgets.S(190)), scroll: false))
        {
            Widgets.SectionLabel("Scale over life");
            float w = ImGui.GetContentRegionAvail().X;
            if (s.NumScaleKeys > 0)
                PropertyGrid.DrawCurve(s.ScaleAnim, (int)s.NumScaleKeys, w, Widgets.S(90));
            else
                Widgets.TextDim("No scale animation keys.");
            Widgets.TextDim($"Base scale {PropertyGrid.FormatFloat(d.ParticleScale.ScaleX)} × {PropertyGrid.FormatFloat(d.ParticleScale.ScaleY)} (random {PropertyGrid.FormatFloat(d.ParticleScale.ScaleRandomX)})");
        }
        ImGui.EndChild();

        // Textures & emitter animations
        if (Widgets.BeginCard("textures", new Vector2(half, Widgets.S(150)), scroll: false))
        {
            Widgets.SectionLabel("Textures");
            int n = 0;
            foreach (var (slot, _, tex) in emitter.UsedSamplers())
            {
                if (tex == null) continue;
                if (n++ > 0) ImGui.SameLine(0, Widgets.S(10));
                ImGui.BeginGroup();
                DrawThumb(tex, Widgets.S(72));
                bool clicked = ImGui.IsItemClicked();
                Widgets.TextColored(Theme.TextFaint, $"slot {slot}");
                ImGui.EndGroup();
                if (clicked) _ctx.Select(tex);
            }
            if (n == 0) Widgets.TextDim("No textures.");
        }
        ImGui.EndChild();
        ImGui.SameLine(0, gap);
        if (Widgets.BeginCard("anims", new Vector2(half, Widgets.S(150))))
        {
            Widgets.SectionLabel("Emitter animations & sub-sections");
            foreach (var sub in emitter.SubSections)
            {
                var info = sub.Description;
                Widgets.TextColored(info.Category == SectionCategory.EmitterAnimation ? Theme.Gold : info.Category == SectionCategory.Field ? Theme.Blue : info.Category == SectionCategory.Plugin ? Theme.Violet : Theme.Teal, sub.Magic);
                ImGui.SameLine(Widgets.S(70));
                ImGui.TextUnformatted(info.DisplayName);
                if (sub.Section is EmitterAnimation anim)
                {
                    ImGui.SameLine();
                    Widgets.TextDim($"{anim.KeyFrames.Count} keys");
                }
            }
            if (emitter.SubSections.Count == 0) Widgets.TextDim("None.");
        }
        ImGui.EndChild();

        if (emitter.Children.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, Widgets.S(4)));
            Widgets.SectionLabel("Child emitters");
            DrawEmitterCards(emitter.Children);
        }
    }

    private static void DrawColorRow(string label, ColorType type, AnimationKeyTable table, int keys, Vector3 constant, float width)
    {
        Widgets.TextDim(label);
        ImGui.SameLine(Widgets.S(80));
        float w = width - Widgets.S(80);
        if (type == ColorType.Animated8Key && keys > 0)
            PropertyGrid.DrawGradient(table, keys, w, Widgets.S(16));
        else
        {
            Widgets.ColorSwatch("##" + label, new Vector4(constant, 1), 12);
            ImGui.SameLine();
            Widgets.TextColored(Theme.TextFaint, FieldLabels.DescribeColorType(type));
        }
    }

    private static void DrawAlphaRow(string label, ColorType type, AnimationKeyTable table, int keys, float constant, float width)
    {
        Widgets.TextDim(label);
        ImGui.SameLine(Widgets.S(80));
        if (type == ColorType.Animated8Key && keys > 0)
            PropertyGrid.DrawCurve(table, keys, width - Widgets.S(80), Widgets.S(20));
        else
            Widgets.TextColored(Theme.TextFaint, $"{PropertyGrid.FormatFloat(constant)} · {FieldLabels.DescribeColorType(type)}");
    }

    /// <summary>Emission window and particle lifetime on a shared frame axis.</summary>
    private static void DrawTimeline(EmitterData d, float width)
    {
        var e = d.Emission;
        bool infinite = e.Duration >= 0x7FFFFFFF || (!e.isOneTime && e.Duration == 0);
        float start = e.Start;
        float emitEnd = e.isOneTime ? start + 1 : infinite ? start + MathF.Max(120, d.ParticleData.Life * 2) : start + e.Duration;
        float life = d.ParticleData.InfiniteLife ? emitEnd - start : d.ParticleData.Life;
        float total = MathF.Max(emitEnd + life, 1) * 1.05f;

        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        float barH = Widgets.S(16), labelW = Widgets.S(100);
        float x0 = p.X + labelW, span = width - labelW - Widgets.S(8);
        float X(float frame) => x0 + frame / total * span;

        void Bar(int row, string label, float from, float to, Vector4 color, string text, bool fadeOut)
        {
            float y = p.Y + row * (barH + Widgets.S(8));
            dl.AddText(new Vector2(p.X, y), Theme.U32(Theme.TextDim), label);
            dl.AddRectFilled(new Vector2(x0, y), new Vector2(x0 + span, y + barH), Theme.U32(Theme.Frame), Widgets.S(3));
            var a = new Vector2(X(from), y);
            var b = new Vector2(MathF.Max(X(to), X(from) + Widgets.S(3)), y + barH);
            uint solid = Theme.U32(Theme.WithAlpha(color, 0.85f));
            uint faded = Theme.U32(Theme.WithAlpha(color, fadeOut ? 0.1f : 0.85f));
            dl.AddRectFilledMultiColor(a, b, solid, faded, faded, solid);
            float textW = ImGui.CalcTextSize(text).X;
            float textY = y + (barH - ImGui.GetTextLineHeight()) * 0.5f;
            if (b.X - a.X > textW + Widgets.S(12))
                dl.AddText(new Vector2(a.X + Widgets.S(6), textY), Theme.U32(Theme.Background), text);
            else
                dl.AddText(new Vector2(b.X + Widgets.S(6), textY), Theme.U32(Theme.TextDim), text);
        }

        Bar(0, "Emitting", start, emitEnd, Theme.Accent,
            e.isOneTime ? "one-time burst" : infinite ? $"{PropertyGrid.FormatFloat(e.Rate)}/emit, continuous" : $"{PropertyGrid.FormatFloat(e.Rate)}/emit · {e.Duration} f", infinite);
        Bar(1, "Particle life", start, start + life, Theme.Gold, d.ParticleData.InfiniteLife ? "infinite" : $"{d.ParticleData.Life} f", false);
        Bar(2, "Last particle", start, emitEnd + life, Theme.Teal, infinite ? "while emitting" : $"ends ≈ frame {emitEnd + life:0}", infinite);
        ImGui.Dummy(new Vector2(width, 3 * (barH + Widgets.S(8))));
        Widgets.TextColored(Theme.TextFaint, $"Frames 0 → {total:0}. Approximate: ignores rate randomness, intervals and emitter animations.");
    }

    private void DrawEmitterTextures(EmitterNode emitter)
    {
        var samplers = emitter.UsedSamplers().Where(s => s.Texture != null).ToList();
        if (samplers.Count == 0)
        {
            Widgets.TextDim("This emitter samples no textures.");
            return;
        }
        _textureSlot = Math.Clamp(_textureSlot, 0, samplers.Count - 1);
        var labels = samplers.Select(s => $"Slot {s.Slot}: {s.Texture!.Name}##slot{s.Slot}").ToList();
        _textureSlot = ImGuiExt.Tabs("slots", labels, _textureSlot);
        var (_, sampler, texture) = samplers[_textureSlot];
        Widgets.TextDim($"Wrap {sampler.WrapU}/{sampler.WrapV} · {(sampler.Filter == 0 ? "linear" : "nearest")} · max LOD {PropertyGrid.FormatFloat(sampler.MaxLOD)} · LOD bias {PropertyGrid.FormatFloat(sampler.LODBias)}");
        _textureViewer.Draw(texture!);
    }

    private void DrawEmitterPrimitive(EmitterNode emitter)
    {
        var options = new List<(string Label, PrimitiveEntry Primitive)>();
        if (emitter.ParticlePrimitive is { } p) options.Add(($"Particle mesh: {p.Name}", p));
        if (emitter.VolumePrimitive is { } v) options.Add(($"Volume shape: {v.Name}", v));
        if (options.Count == 0)
            return;
        _primitiveChoice = Math.Clamp(_primitiveChoice, 0, options.Count - 1);
        if (options.Count > 1)
            _primitiveChoice = ImGuiExt.Tabs("prim_choice", options.Select(o => o.Label).ToList(), _primitiveChoice);
        _primitiveViewer.Draw(options[_primitiveChoice].Primitive);
    }

    // ---- Actors ----

    private void DrawActorOverview(ActorEffectTable actor)
    {
        Widgets.TextDim($"{actor.Effects.Count} effects defined in EffectDataBase/{actor.ActorName}.byml");
        ImGui.Dummy(new Vector2(0, Widgets.S(4)));
        float col1 = Widgets.S(200), col2 = Widgets.S(480);
        foreach (var effect in actor.Effects)
        {
            ImGui.PushID(effect.Name);
            if (Widgets.Link(effect.Name, Theme.Green))
                _ctx.Select(effect);
            ImGui.SameLine(col1);
            foreach (var r in effect.Resources.Select(r => r.ResourceName).Distinct())
            {
                var sets = _ctx.Catalog.FindEmitterSets(r);
                if (sets.Count > 0 ? Widgets.Link(r, Theme.Accent) : Widgets.Link(r, Theme.Error, "Not defined in either ptcl file"))
                    if (sets.Count > 0) _ctx.Select(sets[0]);
                ImGui.SameLine();
            }
            ImGui.SameLine(MathF.Max(col2, ImGui.GetCursorPosX() + Widgets.S(10)));
            string trigger = effect.Actions.Count > 0 ? string.Join(", ", effect.Actions.Select(a => $"{a.ActionName}@{a.StartFrame}")) : effect.HitReactions.Count > 0 ? "hit reaction" : "code";
            Widgets.TextDim($"{effect.JointName ?? "root"} · {trigger}");
            ImGui.PopID();
        }
    }

    private void DrawEffectPreview(ActorEffect effect)
    {
        var sets = effect.Resources.Select(r => r.ResourceName).Distinct()
            .Select(n => _ctx.Catalog.FindEmitterSets(n).FirstOrDefault())
            .OfType<EmitterSetNode>().ToList();
        if (sets.Count == 0)
        {
            Widgets.TextColored(Theme.Error, "None of this effect's resources exist in EffectPtcl or EffectPtclPatch.");
            return;
        }
        if (sets.Count > 1)
        {
            _effectResource = Math.Clamp(_effectResource, 0, sets.Count - 1);
            _effectResource = ImGuiExt.Tabs("effect_resources", sets.Select(s => s.Name).ToList(), _effectResource);
        }
        _preview.Draw(sets[Math.Clamp(_effectResource, 0, sets.Count - 1)], null);
    }

    private void DrawEffectOverview(ActorEffect effect)
    {
        foreach (var name in effect.Resources.Select(r => r.ResourceName).Distinct())
        {
            var sets = _ctx.Catalog.FindEmitterSets(name);
            Widgets.SectionLabel(name);
            if (sets.Count == 0)
            {
                Widgets.TextColored(Theme.Error, "Not defined in EffectPtcl or EffectPtclPatch.");
                continue;
            }
            if (Widgets.Link($"Open emitter set ({sets[0].AllEmitters.Count} emitters, {ItemInfo.SourceLabel(sets[0].Resource)})", Theme.Accent))
                _ctx.Select(sets[0]);
            DrawEmitterCards(sets[0].AllEmitters);
            ImGui.Dummy(new Vector2(0, Widgets.S(8)));
        }
    }
}
