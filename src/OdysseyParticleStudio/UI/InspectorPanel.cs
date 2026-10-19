using System.Numerics;
using ImGuiNET;
using EffectLibrary.EFT2;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.UI;

/// <summary>Right panel: details for the current selection, with links to related items.</summary>
public sealed class InspectorPanel(UiContext ctx)
{
    private const int ListLimit = 150;

    private float Col => Widgets.S(132);

    private EmitterNode? _notesFor;
    private IReadOnlyList<string> _simNotes = [];

    // OPS_INSPECTOR_SCROLL=<px>: scroll the inspector once content exists (for scripted screenshots).
    private float _debugScroll = float.TryParse(Environment.GetEnvironmentVariable("OPS_INSPECTOR_SCROLL"), out var s) ? s : 0;

    public void Draw()
    {
        var selected = ctx.State.Selected;
        Widgets.PanelHeader(Icons.Info, "Inspector", selected != null ? ItemInfo.Kind(selected) : null);

        ImGui.BeginChild("inspector_scroll", Vector2.Zero, false);
        if (_debugScroll > 0 && ImGui.GetScrollMaxY() > 0)
        {
            ImGui.SetScrollY(_debugScroll);
            _debugScroll = 0;
        }
        switch (selected)
        {
            case null:
                Widgets.TextWrappedDim("Select an emitter set, emitter, texture, primitive or actor effect to inspect it.");
                break;
            case EmitterSetNode set:
                DrawSet(set);
                break;
            case EmitterNode emitter:
                DrawEmitter(emitter);
                break;
            case TextureEntry texture:
                DrawTexture(texture);
                break;
            case PrimitiveEntry primitive:
                DrawPrimitive(primitive);
                break;
            case ActorEffectTable actor:
                DrawActor(actor);
                break;
            case ActorEffect effect:
                DrawActorEffect(effect);
                break;
        }
        ImGui.EndChild();
    }

    private static void Title(object item, string text)
    {
        ImGui.PushFont(Fonts.Heading);
        Widgets.TextColored(ItemInfo.Accent(item), ItemInfo.Icon(item));
        ImGui.SameLine();
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopFont();
    }

    private static bool Section(string label, bool defaultOpen = true)
    {
        ImGui.Dummy(new Vector2(0, Widgets.S(2)));
        ImGui.PushStyleColor(ImGuiCol.Header, Theme.PanelRaised);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Theme.FrameHover);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, Theme.FrameActive);
        ImGui.PushFont(Fonts.Semibold);
        bool open = ImGui.CollapsingHeader(label, defaultOpen || Widgets.ExpandAll ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
        ImGui.PopFont();
        ImGui.PopStyleColor(3);
        return open;
    }

    private void SelectLink(object item, string? text = null, Vector4? color = null)
    {
        if (Widgets.Link(text ?? ItemInfo.Label(item), color ?? ItemInfo.Accent(item), ItemInfo.Kind(item)))
            ctx.Select(item);
    }

    // ---- Emitter set ----

    private void DrawSet(EmitterSetNode set)
    {
        var catalog = ctx.Catalog;
        Title(set, set.Name);
        Widgets.Chip(ItemInfo.SourceLabel(set.Resource), ItemInfo.SourceColor(set.Resource), $"Defined in {set.Resource.Label}");
        ImGui.SameLine();
        Widgets.Chip($"{set.AllEmitters.Count} emitters", Theme.Teal);
        if (catalog.SetsInBothFiles.Contains(set.Name))
        {
            ImGui.SameLine();
            if (set.Resource.Source == PtclSource.Patch)
                Widgets.Chip("overrides base", Theme.Gold, "A set with the same name also exists in the base file.");
            else
                Widgets.Chip("overridden by patch", Theme.TextFaint, "The patch file defines a set with the same name.");
        }

        var usages = catalog.GetUsages(set.Name);
        if (Section($"Used by actors ({usages.Count})"))
        {
            if (usages.Count == 0)
                Widgets.TextWrappedDim("Not referenced from EffectDataBase. It may be spawned by name from code or by stage/scene data.");
            DrawUsages(usages);
        }

        if (Section("Emitters"))
        {
            foreach (var emitter in set.AllEmitters)
            {
                ImGui.Indent(emitter.Depth * Widgets.S(14));
                SelectLink(emitter);
                ImGui.SameLine();
                Widgets.TextDim($"#{emitter.Data.ShaderReferences.ShaderIndex}  {emitter.UsedSamplers().Count()} tex");
                ImGui.Unindent(emitter.Depth * Widgets.S(14));
            }
        }

        if (Section("Set data", false))
        {
            Widgets.KeyValue("Index", set.Index.ToString(), Col);
            Widgets.KeyValue("Unknown 1", $"0x{set.Set.Unknown1:X8}", Col);
            Widgets.KeyValue("Unknown 2", $"0x{set.Set.Unknown2:X8}", Col);
        }
    }

    private void DrawUsages(IReadOnlyList<EffectUsage> usages)
    {
        foreach (var usage in usages.Take(ListLimit))
        {
            SelectLink(usage.Effect, $"{usage.Effect.Owner.ActorName} › {usage.Effect.Name}");
            if (usage.Reference.MaterialType != null)
            {
                ImGui.SameLine();
                Widgets.Chip(usage.Reference.MaterialType, Theme.Blue, "Chosen when the floor material matches (MaterialType).");
            }
        }
        if (usages.Count > ListLimit)
            Widgets.TextDim($"…and {usages.Count - ListLimit} more");
    }

    // ---- Emitter ----

    private void DrawEmitter(EmitterNode emitter)
    {
        var d = emitter.Data;
        Title(emitter, emitter.Name);

        // Breadcrumb: Set › Parent › Emitter
        SelectLink(emitter.Set, emitter.Set.Name);
        var chain = new List<EmitterNode>();
        for (var p = emitter.Parent; p != null; p = p.Parent) chain.Insert(0, p);
        foreach (var p in chain)
        {
            ImGui.SameLine(); Widgets.TextDim("›"); ImGui.SameLine();
            SelectLink(p);
        }

        Widgets.Chip(ItemInfo.SourceLabel(emitter.Set.Resource), ItemInfo.SourceColor(emitter.Set.Resource));
        if (emitter.IsChild) { ImGui.SameLine(); Widgets.Chip("child", Theme.Violet); }
        ImGui.SameLine();
        Widgets.Chip($"shader #{d.ShaderReferences.ShaderIndex}", Theme.Blue);
        if (d.ShaderReferences.ComputeShaderIndex >= 0)
        {
            ImGui.SameLine();
            Widgets.Chip($"compute #{d.ShaderReferences.ComputeShaderIndex}", Theme.Gold, "References a compute shader variation (GRSC), likely a GPU-simulated emitter.");
        }

        if (Section("Summary"))
        {
            var e = d.Emission;
            Widgets.KeyValue("Emission", e.isOneTime ? $"one-time burst at frame {e.Start}" : $"frames {e.Start} → {(e.Duration >= 0x7FFFFFFF ? "∞" : (e.Start + e.Duration).ToString())}", Col);
            Widgets.KeyValue("Rate", $"{PropertyGrid.FormatFloat(e.Rate)}{(e.RateRandom != 0 ? $" ± {PropertyGrid.FormatFloat(e.RateRandom)}" : "")} every {Math.Max(1, e.Interval)} frame(s)", Col);
            Widgets.KeyValue("Particle life", d.ParticleData.InfiniteLife ? "infinite" : $"{d.ParticleData.Life} frames{(d.ParticleData.LifeRandom != 0 ? $" (-{d.ParticleData.LifeRandom} random)" : "")}", Col);
            var vol = FieldLabels.Describe(typeof(EmitterShapeInfo), nameof(EmitterShapeInfo.VolumeType), d.ShapeInfo.VolumeType);
            Widgets.KeyValue("Volume", $"{vol?.Display ?? d.ShapeInfo.VolumeType.ToString()}  r=({PropertyGrid.FormatFloat(d.ShapeInfo.VolumeRadiusX)}, {PropertyGrid.FormatFloat(d.ShapeInfo.VolumeRadiusY)}, {PropertyGrid.FormatFloat(d.ShapeInfo.VolumeRadiusZ)})", Col);
            var bb = FieldLabels.Describe(typeof(ParticleData), nameof(ParticleData.BillboardType), d.ParticleData.BillboardType);
            Widgets.KeyValue("Billboard type", $"{d.ParticleData.BillboardType} · {bb?.Display ?? "?"}", Col);
            Widgets.KeyValue("Scale", $"{PropertyGrid.FormatFloat(d.ParticleScale.ScaleX)} × {PropertyGrid.FormatFloat(d.ParticleScale.ScaleY)}", Col);
            Widgets.KeyValue("Velocity", $"omni {PropertyGrid.FormatFloat(d.ParticleVelocity.AllDirection)}, dir {PropertyGrid.FormatFloat(d.ParticleVelocity.DesignatedDirScale)}", Col);
            Widgets.KeyValue("Gravity", $"{PropertyGrid.FormatFloat(d.EmitterStatic.GravityScale)} along ({PropertyGrid.FormatFloat(d.EmitterStatic.GravityDirX)}, {PropertyGrid.FormatFloat(d.EmitterStatic.GravityDirY)}, {PropertyGrid.FormatFloat(d.EmitterStatic.GravityDirZ)})", Col);
            var blend = FieldLabels.Describe(typeof(EmitterRenderState), nameof(EmitterRenderState.BlendType), d.RenderState.BlendType);
            Widgets.KeyValue("Blend", $"{d.RenderState.BlendType} · {blend?.Display ?? "?"}", Col);
            Widgets.Key("Colour 0", Col);
            Widgets.ColorSwatch("##c0", new Vector4(d.ParticleColor.Color0R, d.ParticleColor.Color0G, d.ParticleColor.Color0B, d.ParticleColor.Alpha0));
            ImGui.SameLine();
            Widgets.TextDim($"{FieldLabels.DescribeColorType(d.ParticleColor.Color0Type)} / alpha {FieldLabels.DescribeColorType(d.ParticleColor.Alpha0Type)}");
            Widgets.Key("Colour 1", Col);
            Widgets.ColorSwatch("##c1", new Vector4(d.ParticleColor.Color1R, d.ParticleColor.Color1G, d.ParticleColor.Color1B, d.ParticleColor.Alpha1));
            ImGui.SameLine();
            Widgets.TextDim($"{FieldLabels.DescribeColorType(d.ParticleColor.Color1Type)} / alpha {FieldLabels.DescribeColorType(d.ParticleColor.Alpha1Type)}");
        }

        var samplers = emitter.UsedSamplers().ToList();
        if (Section($"Textures ({samplers.Count})"))
        {
            foreach (var (slot, sampler, texture) in samplers)
            {
                float thumb = Widgets.S(40);
                var gpu = texture != null ? ctx.Textures.Get(texture, thumbnail: true) : null;
                var p = ImGui.GetCursorScreenPos();
                Widgets.Checkerboard(p, p + new Vector2(thumb), Widgets.S(5));
                if (gpu != null && texture != null)
                {
                    var size = Widgets.Fit(texture.Width, texture.Height, new Vector2(thumb));
                    ImGui.GetWindowDrawList().AddImage(gpu.ImGuiId, p + (new Vector2(thumb) - size) * 0.5f, p + (new Vector2(thumb) + size) * 0.5f);
                }
                ImGui.Dummy(new Vector2(thumb));
                ImGui.SameLine();
                ImGui.BeginGroup();
                Widgets.TextDim($"Slot {slot}");
                ImGui.SameLine();
                if (texture != null) SelectLink(texture);
                else Widgets.TextColored(Theme.Error, $"missing 0x{sampler.TextureID:X16}");
                Widgets.TextDim($"{texture?.Format.Name}  {texture?.Width}×{texture?.Height}  wrap {sampler.WrapU}/{sampler.WrapV}  {(sampler.Filter == 0 ? "linear" : "nearest")}");
                ImGui.EndGroup();
            }
        }

        var particlePrim = emitter.ParticlePrimitive;
        var volumePrim = emitter.VolumePrimitive;
        if ((particlePrim != null || volumePrim != null) && Section("Primitives"))
        {
            if (particlePrim != null) { Widgets.Key("Particle mesh", Col); SelectLink(particlePrim); }
            if (volumePrim != null) { Widgets.Key("Volume shape", Col); SelectLink(volumePrim); }
        }

        if (emitter.SubSections.Count > 0 && Section($"Sub-sections ({emitter.SubSections.Count})"))
        {
            foreach (var sub in emitter.SubSections)
                DrawSubSection(sub);
        }

        if (!ReferenceEquals(_notesFor, emitter))
        {
            _notesFor = emitter;
            _simNotes = new OdysseyParticleStudio.Sim.EmitterDefinition(emitter).Limitations;
        }
        var simNotes = _simNotes;
        if (simNotes.Count > 0 && Section($"Simulation notes ({simNotes.Count})"))
        {
            foreach (var note in simNotes)
                Widgets.TextColored(Theme.Warning, Icons.With(Icons.Warning, note));
        }

        if (emitter.Children.Count > 0 && Section($"Child emitters ({emitter.Children.Count})"))
            foreach (var child in emitter.Children)
                SelectLink(child);

        if (Section("Emitter data (raw)", false))
            PropertyGrid.Draw(d, "emitterdata", emitter.Set.Resource.VfxVersion);
    }

    private static readonly Dictionary<SectionCategory, Vector4> CategoryColors = new()
    {
        [SectionCategory.EmitterAnimation] = Theme.Gold,
        [SectionCategory.Field] = Theme.Blue,
        [SectionCategory.Plugin] = Theme.Violet,
        [SectionCategory.CustomData] = Theme.Teal,
    };

    private void DrawSubSection(SubSectionInfo subInfo)
    {
        var sub = subInfo.Section;
        string magic = subInfo.Magic;
        var info = subInfo.Description;
        var color = CategoryColors.GetValueOrDefault(info.Category, Theme.TextDim);
        Widgets.Chip(magic, color, $"{info.Category}: {info.DisplayName}");
        ImGui.SameLine();

        if (sub is EmitterAnimation anim)
        {
            bool open = ImGui.TreeNodeEx($"{info.DisplayName}##{magic}", Widgets.TreeFlags());
            ImGui.SameLine();
            Widgets.TextDim($"{anim.KeyFrames.Count} keys{(anim.Loop ? " · loop" : "")}{(anim.Enable ? "" : " · disabled")}");
            if (open)
            {
                foreach (var k in anim.KeyFrames)
                {
                    Widgets.TextDim($"t {k.Time:0.###}");
                    ImGui.SameLine(Widgets.S(90));
                    ImGui.TextUnformatted($"{PropertyGrid.FormatFloat(k.X)}  {PropertyGrid.FormatFloat(k.Y)}  {PropertyGrid.FormatFloat(k.Z)}");
                }
                ImGui.TreePop();
            }
            return;
        }

        int size = subInfo.DataSize;
        bool expanded = ImGui.TreeNodeEx($"{info.DisplayName}##{magic}{sub.GetHashCode()}", Widgets.TreeFlags());
        ImGui.SameLine();
        Widgets.TextDim($"{size} bytes");
        if (expanded)
        {
            if (sub.Data != null)
                HexDump(sub.Data, 256);
            ImGui.TreePop();
        }
    }

    private static void HexDump(byte[] data, int max)
    {
        ImGui.PushFont(Fonts.Mono);
        float charW = ImGui.CalcTextSize("0").X;
        int fit = (int)((ImGui.GetContentRegionAvail().X - 6 * charW) / (3 * charW));
        int perRow = fit >= 16 ? 16 : fit >= 8 ? 8 : 4;
        int length = Math.Min(data.Length, max);
        for (int row = 0; row < length; row += perRow)
        {
            var bytes = data.AsSpan(row, Math.Min(perRow, length - row));
            string hex = string.Join(" ", bytes.ToArray().Select(b => b.ToString("X2")));
            Widgets.TextColored(Theme.TextFaint, $"{row:X4}");
            ImGui.SameLine();
            ImGui.TextUnformatted(hex);
        }
        ImGui.PopFont();
        if (data.Length > max)
            Widgets.TextDim($"… {data.Length - max} more bytes");

        // Most custom data is float parameters; show that interpretation too.
        if (data.Length >= 4 && data.Length % 4 == 0)
        {
            var floats = Enumerable.Range(0, Math.Min(data.Length / 4, 24)).Select(i => BitConverter.ToSingle(data, i * 4));
            ImGui.PushTextWrapPos(0);
            Widgets.TextColored(Theme.TextDim, "as f32: " + string.Join(", ", floats.Select(PropertyGrid.FormatFloat)) + (data.Length / 4 > 24 ? ", …" : ""));
            ImGui.PopTextWrapPos();
        }
    }

    // ---- Texture ----

    private void DrawTexture(TextureEntry texture)
    {
        Title(texture, texture.Name);
        if (texture.Resource != null)
            Widgets.Chip(ItemInfo.SourceLabel(texture.Resource), ItemInfo.SourceColor(texture.Resource));
        ImGui.SameLine();
        Widgets.Chip(texture.Format.Name, Theme.Gold);

        if (Section("Info"))
        {
            Widgets.KeyValue("Size", $"{texture.Width} × {texture.Height}", Col);
            Widgets.KeyValue("Mips", texture.MipCount.ToString(), Col);
            Widgets.KeyValue("Layers", texture.LayerCount.ToString(), Col);
            Widgets.KeyValue("Components", string.Join(" ", texture.ChannelMapping.Select(c => c.ToString()[0])), Col);
            Widgets.KeyValue("Tile mode", $"{texture.Texture.TileMode}, block height {1 << (int)texture.Texture.BlockHeightLog2}", Col);
            Widgets.KeyValue("Data size", $"{texture.Texture.ImageSize / 1024.0:0.#} KB", Col);
            Widgets.KeyValue("Id", $"0x{texture.Id:X16}", Col);
        }

        var users = ctx.Catalog.GetTextureUsers(texture);
        if (Section($"Used by emitters ({users.Count})"))
            DrawEmitterList(users);
    }

    private void DrawEmitterList(IReadOnlyList<EmitterNode> emitters)
    {
        foreach (var e in emitters.Take(ListLimit))
            SelectLink(e, e.Path);
        if (emitters.Count > ListLimit)
            Widgets.TextDim($"…and {emitters.Count - ListLimit} more");
    }

    // ---- Primitive ----

    private void DrawPrimitive(PrimitiveEntry primitive)
    {
        Title(primitive, primitive.Name);
        Widgets.Chip(ItemInfo.SourceLabel(primitive.Resource), ItemInfo.SourceColor(primitive.Resource));
        ImGui.SameLine();
        Widgets.Chip(primitive.Kind == PrimitiveKind.Bfres ? "G3PR · BFRES" : "PRIM · legacy", Theme.Blue);

        if (Section("Info"))
        {
            Widgets.KeyValue("Id", $"0x{primitive.Id:X16}", Col);
            try
            {
                var mesh = primitive.GetMesh();
                Widgets.KeyValue("Vertices", mesh.Positions.Length.ToString("N0"), Col);
                Widgets.KeyValue("Triangles", mesh.TriangleCount.ToString("N0"), Col);
                var size = mesh.BoundsMax - mesh.BoundsMin;
                Widgets.KeyValue("Bounds", $"{PropertyGrid.FormatFloat(size.X)} × {PropertyGrid.FormatFloat(size.Y)} × {PropertyGrid.FormatFloat(size.Z)}", Col);
            }
            catch (Exception ex)
            {
                Widgets.TextColored(Theme.Error, $"Could not read mesh: {ex.Message}");
            }
            if (primitive.Model is { } model)
            {
                Widgets.KeyValue("Shapes", model.Shapes.Count.ToString(), Col);
                Widgets.KeyValue("Attributes", string.Join(", ", model.VertexBuffers.SelectMany(v => v.Attributes.Keys).Distinct()), Col);
            }
        }

        var users = ctx.Catalog.GetPrimitiveUsers(primitive);
        if (Section($"Used by emitters ({users.Count})"))
            DrawEmitterList(users);
    }

    // ---- Actors ----

    private void DrawActor(ActorEffectTable actor)
    {
        Title(actor, actor.ActorName);
        Widgets.Chip($"{actor.Effects.Count} effects", Theme.Green);
        if (actor.MatrixList.Count > 0)
        {
            ImGui.SameLine();
            Widgets.Chip($"{actor.MatrixList.Count} matrices", Theme.Blue, string.Join(", ", actor.MatrixList));
        }

        if (Section("Effects"))
        {
            foreach (var effect in actor.Effects)
            {
                SelectLink(effect, effect.Name);
                ImGui.SameLine();
                var names = effect.Resources.Select(r => r.ResourceName).Distinct().ToList();
                bool resolved = names.All(n => ctx.Catalog.FindEmitterSets(n).Count > 0);
                Widgets.TextColored(resolved ? Theme.TextDim : Theme.Error, string.Join(", ", names));
            }
        }
        if (actor.MatrixList.Count > 0 && Section("Matrix list", false))
            foreach (var m in actor.MatrixList)
                ImGui.BulletText(m);
    }

    private void DrawActorEffect(ActorEffect effect)
    {
        Title(effect, effect.Name);
        SelectLink(effect.Owner, effect.Owner.ActorName);

        if (Section("Resources"))
        {
            foreach (var r in effect.Resources)
            {
                var sets = ctx.Catalog.FindEmitterSets(r.ResourceName);
                if (sets.Count > 0)
                    SelectLink(sets[0], r.ResourceName);
                else
                {
                    Widgets.TextColored(Theme.Error, Icons.With(Icons.Warning, r.ResourceName));
                    if (ImGui.IsItemHovered())
                        Widgets.Tooltip("No emitter set with this name in EffectPtcl or EffectPtclPatch.");
                }
                if (sets.Count > 1) { ImGui.SameLine(); Widgets.Chip("patch + base", Theme.Gold); }
                if (r.MaterialType != null) { ImGui.SameLine(); Widgets.Chip(r.MaterialType, Theme.Blue, "Floor material variant"); }
                if (r.JointName != null || r.Scale != null || r.PosOffset != null)
                {
                    ImGui.Indent();
                    if (r.JointName != null) Widgets.KeyValue("Joint", r.JointName, Col);
                    if (r.PosOffset is { } o) Widgets.KeyValue("Offset", Vec(o), Col);
                    if (r.Scale is { } s) Widgets.KeyValue("Scale", PropertyGrid.FormatFloat(s), Col);
                    if (r.ParticleScale is { } ps) Widgets.KeyValue("Particle scale", PropertyGrid.FormatFloat(ps), Col);
                    ImGui.Unindent();
                }
            }
        }

        if (Section("Placement"))
        {
            Widgets.KeyValue("Joint", effect.JointName ?? "(actor root)", Col);
            if (effect.PosOffset is { } pos) Widgets.KeyValue("Offset", Vec(pos), Col);
            if (effect.Rotate is { } rot) Widgets.KeyValue("Rotate", Vec(rot), Col);
            if (effect.Scale is { } scale) Widgets.KeyValue("Scale", PropertyGrid.FormatFloat(scale), Col);
            if (effect.ParticleScale is { } pscale) Widgets.KeyValue("Particle scale", PropertyGrid.FormatFloat(pscale), Col);
            if (effect.EmitRatio is { } ratio) Widgets.KeyValue("Emit ratio", PropertyGrid.FormatFloat(ratio), Col);
            if (effect.FarClipDistance is { } far) Widgets.KeyValue("Far clip", PropertyGrid.FormatFloat(far), Col);
            if (effect.ForceCalcFrame is { } calc) Widgets.KeyValue("Force calc frames", calc.ToString(), Col);
            if (effect.Color is { } color)
            {
                Widgets.Key("Colour", Col);
                Widgets.ColorSwatch("##fxcolor", color);
            }
            if (effect.DrawCategory != null) Widgets.KeyValue("Draw category", effect.DrawCategory, Col);
        }

        if (effect.Flags.Count > 0 && Section("Flags"))
        {
            float avail = ImGui.GetContentRegionAvail().X;
            float x = 0;
            foreach (var flag in effect.Flags.OrderBy(f => f))
            {
                float w = ImGui.CalcTextSize(flag).X + Widgets.S(20);
                if (x > 0 && x + w < avail) ImGui.SameLine();
                else x = 0;
                Widgets.Chip(flag, Theme.Teal);
                x += w;
            }
        }

        if (effect.Actions.Count > 0 && Section($"Triggered by actions ({effect.Actions.Count})"))
        {
            foreach (var a in effect.Actions)
            {
                ImGui.TextUnformatted(a.ActionName);
                ImGui.SameLine(Widgets.S(170));
                Widgets.TextDim($"frame {a.StartFrame}{(a.EndFrame is { } end ? $"–{end}" : "")}{(a.KeepEmitter ? " · keep emitter" : "")}");
            }
        }

        if (effect.HitReactions.Count > 0 && Section($"Hit reactions ({effect.HitReactions.Count})"))
            foreach (var h in effect.HitReactions)
                ImGui.BulletText(h.ReactionName);

        if (Section("Raw BYML", false))
            DrawByml(effect.Raw);
    }

    private static string Vec(Vector3 v) => $"{PropertyGrid.FormatFloat(v.X)}, {PropertyGrid.FormatFloat(v.Y)}, {PropertyGrid.FormatFloat(v.Z)}";

    private void DrawByml(object? node, string? key = null)
    {
        switch (node)
        {
            case IReadOnlyDictionary<string, object?> hash:
                if (key == null || ImGui.TreeNodeEx($"{key}##{key}{hash.GetHashCode()}", Widgets.TreeFlags()))
                {
                    foreach (var kv in hash)
                        DrawByml(kv.Value, kv.Key);
                    if (key != null) ImGui.TreePop();
                }
                break;
            case List<object?> list:
                if (ImGui.TreeNodeEx($"{key} [{list.Count}]##{key}{list.GetHashCode()}", Widgets.TreeFlags()))
                {
                    for (int i = 0; i < list.Count; i++)
                        DrawByml(list[i], $"[{i}]");
                    ImGui.TreePop();
                }
                break;
            default:
                Widgets.KeyValue(key ?? "", node == null ? "null" : PropertyGrid.FormatValue(node), Col);
                break;
        }
    }
}
