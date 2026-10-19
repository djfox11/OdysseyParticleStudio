using System.Numerics;
using ImGuiNET;
using OdysseyParticleStudio.Preview;
using OdysseyParticleStudio.Rendering;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Smo.Actors;
using OdysseyParticleStudio.Smo.Graphics;

namespace OdysseyParticleStudio.UI;

/// <summary>
/// Plays an actor's model and animations with the effects EffectDataBase attaches to them: pick an action, and its
/// effects start on the frames and joints the game uses; effects the game starts from code can be fired by hand.
/// </summary>
public sealed class ActorPanel(UiContext ctx)
{
    private readonly ActorPlayer _player = new();
    private readonly OrbitView _view = new();
    private readonly ParticleRenderOptions _renderOptions = new() { Tonemapping = Tonemapping.Clamp };
    private readonly List<EmitterBatch> _batches = [];
    private string _actionFilter = "";
    private bool _effectActionsOnly;
    private bool _showModel = true, _showJoints, _showAnchors = true, _gameMaterials = true, _showSky = true;
    private Models.Pose? _skyPose;
    private int _materialFallbacks, _materialDrawn;

    /// <summary>How the last frame drew the actor's meshes (for scripted captures).</summary>
    public string? MaterialStatus => _player.Actor == null ? null
        : $"{_player.Actor.Name}: {_materialDrawn} meshes with game materials, {_materialFallbacks} with simple shading" +
          (ctx.Materials.Failures.Count > 0 ? "; failed: " + string.Join("; ", ctx.Materials.Failures.Select(f => $"{f.Key}: {f.Value}")) : "") +
          (ctx.Materials.EnvironmentError is { } e ? $"; environment: {e}" : "") +
          (_lightingSource == LightingSource.Css ? "; lighting: Cafe Shader Studio"
              : $"; lighting: {ctx.Lighting?.Preset?.Name ?? ctx.GraphicsError ?? "none"}" +
                (ctx.Lighting is { IsActive: true } l ? $" (cube {_player.Actor.Body.MaterialCategory}: {l.CubeFor(_player.Actor.Body.MaterialCategory)})" : "") +
                (ctx.Lighting?.Error is { } le ? $"; light map: {le}" : "") +
                (ctx.Deferred.Error is { } de ? $"; deferred: {de}" : "") +
                (ctx.AglShaders.Failures.Count > 0 ? "; agl: " + string.Join("; ", ctx.AglShaders.Failures.Select(f => $"{f.Key}: {f.Value}")) : ""));
    private LightingSource _lightingSource = LightingSource.Stage;
    private string _lightingStage = DefaultLightingStage;
    private int _lightingArea;
    private string? _lightingPreset;
    private string _lightingFilter = "";
    private string? _framedActor;
    private ActorEffect? _pendingFocus;
    private (Vector3 Center, float Radius)? _bounds;

    public ActorPlayer Player => _player;
    public ParticleRenderOptions RenderOptions => _renderOptions;

    /// <summary>Draws the panel for an effect table; <paramref name="focus"/> picks an action that triggers that effect (or fires it).</summary>
    public void Draw(ActorEffectTable table, ActorEffect? focus)
    {
        string? archive = ActorLoader.FindArchive(ctx.Catalog.RomFs, table.ActorName);
        if (archive == null)
        {
            Widgets.TextWrappedDim($"No model archive ObjectData/{table.ActorName}.szs: these effects belong to a stage object or are only used from code.");
            return;
        }

        var load = ctx.LoadActor(archive);
        if (!load.IsCompleted)
        {
            Widgets.Spinner(Widgets.S(8), Theme.Accent);
            ImGui.SameLine();
            Widgets.TextDim($"Loading {archive}…");
            return;
        }
        if (load.IsFaulted)
        {
            Widgets.TextColored(Theme.Error, $"Could not load {archive}: {load.Exception?.GetBaseException().Message}");
            return;
        }

        var actor = load.Result;
        _player.Show(actor, ctx.Catalog);
        if (_framedActor != actor.Name)
        {
            _framedActor = actor.Name;
            _view.Reset();
            _bounds = null;
            _pendingFocus = focus;
        }
        if (focus != null && !ReferenceEquals(focus, _pendingFocus) && _framedActor == actor.Name)
            _pendingFocus = focus;
        ApplyFocus(actor);

        _player.Update(ImGui.GetIO().DeltaTime);
        _player.Evaluate();
        ApplyLighting();
        var preset = _lightingSource != LightingSource.Css ? ctx.Lighting?.Preset : null;
        ctx.HdrCompose.Preset = preset;
        ctx.HdrCompose.ColorCorrection = preset != null ? ctx.Graphics?.GetColorCorrection(preset.FileName) : null;
        _renderOptions.Compose = preset != null && !SkipPasses.Contains("compose") ? ctx.HdrCompose : null;
        _renderOptions.Scene = preset != null && ctx.Lighting is { } l ? l.SceneForEffects() : null;
        _renderOptions.SceneBackground = Sky(preset) != null;

        float sideW = MathF.Min(Widgets.S(300), ImGui.GetContentRegionAvail().X * 0.34f);
        float timelineH = ImGui.GetFrameHeightWithSpacing() * 2 + Widgets.S(10);
        ImGui.BeginGroup();
        var viewSize = new Vector2(ImGui.GetContentRegionAvail().X - sideW - Widgets.S(8), ImGui.GetContentRegionAvail().Y - timelineH);
        DrawViewport(actor, Vector2.Max(viewSize, new Vector2(64)));
        DrawTimeline(viewSize.X);
        ImGui.EndGroup();

        ImGui.SameLine(0, Widgets.S(8));
        ImGui.BeginChild("actor_side", new Vector2(sideW, 0), false);
        DrawSidebar(actor);
        ImGui.EndChild();
    }

    /// <summary>Shows an effect once: play an action that triggers it, or fire it if only code starts it.</summary>
    private void ApplyFocus(Actor actor)
    {
        if (_pendingFocus is not { } effect)
            return;
        _pendingFocus = null;
        var action = effect.Actions.Select(a => a.ActionName).FirstOrDefault(actor.Actions.Contains);
        if (action != null)
        {
            if (action != _player.Action)
                _player.SetAction(action);
        }
        else
        {
            _player.Fire(effect);
        }
    }

    // ---- Viewport ----

    /// <summary>Framing sphere: the body plus the parts where they sit in the first posed frame (computed once per actor).</summary>
    private (Vector3 Center, float Radius) Bounds(Actor actor)
    {
        if (_bounds is { } cached)
            return cached;
        var min = actor.Body.Model.BoundsMin;
        var max = actor.Body.Model.BoundsMax;
        foreach (var part in actor.Parts)
        {
            var world = _player.PartWorld(part);
            var (pMin, pMax) = (part.Model.Model.BoundsMin, part.Model.Model.BoundsMax);
            for (int corner = 0; corner < 8; corner++)
            {
                var p = Vector3.Transform(new Vector3((corner & 1) != 0 ? pMax.X : pMin.X, (corner & 2) != 0 ? pMax.Y : pMin.Y, (corner & 4) != 0 ? pMax.Z : pMin.Z), world);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        }
        var center = (min + max) * 0.5f;
        float radius = MathF.Max(Vector3.Distance(min, max) * 0.5f, 20);
        _bounds = (center, radius * 1.2f);
        return _bounds.Value;
    }

    private void DrawViewport(Actor actor, Vector2 size)
    {
        var min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##actor_viewport", size);
        bool hovered = ImGui.IsItemHovered(), active = ImGui.IsItemActive();
        var max = min + size;
        var (center, radius) = Bounds(actor);
        var camera = _view.Update(size, center, radius, hovered, active);
        ctx.LastViewport = new ViewportCapture("actor", min, size, camera, _player.Action, _player.Time);
        // For EmitBillboard effects (applied from the next evaluation): +Z towards the viewer.
        var back = -camera.Forward;
        _player.CameraRotation = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            camera.Right.X, camera.Right.Y, camera.Right.Z, 0,
            camera.Up.X, camera.Up.Y, camera.Up.Z, 0,
            back.X, back.Y, back.Z, 0,
            0, 0, 0, 1));

        _batches.Clear();
        foreach (var run in _player.Runs)
            BatchBuilder.Add(_batches, run.Simulation, run.Particles, run.LocalFrame, camera.Position, ctx.Textures);
        _renderOptions.GridSpacing = MathF.Pow(10, MathF.Floor(MathF.Log10(MathF.Max(radius, 1) / 2)));
        ctx.ParticleRenderer.Render(_batches, camera, (int)size.X, (int)size.Y, _renderOptions, _player.Time,
            _showModel ? (cam, targets) => DrawModels(actor, cam, targets) : null);

        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(min, max, true);
        dl.AddImageRounded((IntPtr)ctx.ParticleRenderer.OutputTexture, min, max, new Vector2(0, 1), new Vector2(1, 0), 0xFFFFFFFF, Widgets.S(6));

        if (_showJoints && _player.BodyPose is { } pose)
        {
            var bones = actor.Body.Model.Skeleton.Bones;
            for (int i = 0; i < bones.Count; i++)
            {
                if (!OrbitView.Project(camera, min, size, pose.World[i].Translation, out var a))
                    continue;
                dl.AddCircleFilled(a, Widgets.S(2.5f), Theme.U32(Theme.WithAlpha(Theme.Teal, 0.8f)));
                if (bones[i].Parent >= 0 && OrbitView.Project(camera, min, size, pose.World[bones[i].Parent].Translation, out var b))
                    dl.AddLine(a, b, Theme.U32(Theme.WithAlpha(Theme.Teal, 0.4f)), Widgets.S(1));
            }
        }
        if (_showAnchors)
        {
            foreach (var run in _player.Runs)
            {
                var origin = run.Simulation.Emitters.Count > 0 ? run.Simulation.Emitters[0].StateAt(run.LocalFrame).Transform.Translation : Vector3.Zero;
                if (!OrbitView.Project(camera, min, size, origin, out var s))
                    continue;
                var color = run.JointMissing ? Theme.Warning : Theme.Gold;
                dl.AddCircle(s, Widgets.S(5), Theme.U32(color), 16, Widgets.S(1.5f));
                dl.AddText(s + new Vector2(Widgets.S(7), -Widgets.S(7)), Theme.U32(Theme.WithAlpha(color, 0.9f)), run.Instance.Effect.Name);
            }
        }

        int particles = _player.Runs.Sum(r => r.Particles.Count);
        string overlay = $"{actor.Name} · {_player.Action ?? "(no action)"} · frame {_player.Time:0}" +
                         (_player.FrameCount > 0 ? $" (anim {(_player.AnimationLoops ? _player.Time % _player.FrameCount : MathF.Min(_player.Time, _player.FrameCount)):0}/{_player.FrameCount})" : "") +
                         $"  ·  {_player.Runs.Count} effects, {particles:N0} particles  ·  {_player.LastEvaluateTime.TotalMilliseconds:0.0} ms";
        dl.AddText(min + new Vector2(Widgets.S(10), Widgets.S(8)), Theme.U32(Theme.WithAlpha(Theme.Text, 0.75f)), overlay);
        dl.AddText(new Vector2(min.X + Widgets.S(10), max.Y - ImGui.GetTextLineHeight() - Widgets.S(8)), Theme.U32(Theme.WithAlpha(Theme.Text, 0.4f)),
            "drag: orbit · right-drag: pan · wheel: zoom");
        dl.AddRect(min, max, Theme.U32(Theme.Border), Widgets.S(6));
        dl.PopClipRect();
    }

    /// <summary>
    /// Draws the body and parts: with SMO's material shaders where their programs are ready (CSS-style lighting), and
    /// the simple preview shading for the rest (while programs compile, or if one fails).
    /// </summary>
    private void DrawModels(Actor actor, ParticleCamera camera, SceneTargets targets)
    {
        if (_player.BodyPose is not { } pose)
            return;
        var archive = _gameMaterials && ctx.MaterialShaders is { IsCompletedSuccessfully: true } load ? load.Result : null;
        var lighting = _lightingSource != LightingSource.Css && ctx.Lighting is { IsActive: true } l ? l : null;
        // The stage cube (from the area's sky) is lighting data, so it's captured whether or not the sky is shown.
        if (lighting != null)
        {
            int stageCube = 0;
            if (SkyModel(lighting.Preset) is { } skyModel && ctx.SkyShaders is { IsCompletedSuccessfully: true } skyArchive)
                stageCube = ctx.SkyCubes.Capture(lighting.Preset!.SkyName!, skyModel.Body, ctx.Materials, skyArchive.Result, ctx.Textures);
            lighting.StageCube = stageCube;
        }
        if (archive != null)
            ctx.Materials.BeginFrame(camera, targets.Width, targets.Height, lighting);

        var models = new List<(ActorModel Model, Models.Pose Pose, Matrix4x4 World, Func<Models.MeshData, bool> Visible)>
        {
            (actor.Body, pose, Matrix4x4.Identity, _player.IsBodyMeshVisible),
        };
        foreach (var (part, partPose) in _player.PartPoses)
            models.Add((part.Model, partPose, _player.PartWorld(part), mesh => _player.IsPartMeshVisible(part, mesh)));
        var drawn = models.Select(_ => new HashSet<Models.MeshData>()).ToList();

        void MaterialPass(MaterialPass pass)
        {
            if (archive == null)
                return;
            for (int i = 0; i < models.Count; i++)
            {
                var (model, modelPose, world, visible) = models[i];
                drawn[i].UnionWith(ctx.Materials.Draw(model.Model, modelPose, world, visible, archive, ctx.Textures, model.MaterialCategory, pass));
            }
        }

        // As the game orders it: the sky, opaque materials into the G-buffer, the deferred directional light (and fog),
        // then translucent materials blended into the light buffer.
        if (lighting != null && Sky(lighting.Preset) is { } sky && ctx.SkyShaders is { IsCompletedSuccessfully: true } skyShaders)
        {
            targets.BindLightBuffer();
            if (_skyPose == null || !ReferenceEquals(_skyPoseModel, sky.Body.Model))
                (_skyPose, _skyPoseModel) = (new Models.Pose(sky.Body.Model.Skeleton), sky.Body.Model);
            ctx.Materials.Draw(sky.Body.Model, _skyPose, Matrix4x4.Identity, _ => true, skyShaders.Result, ctx.Textures,
                pass: Rendering.MaterialPass.Opaque, background: true);
        }
        targets.BindGBuffer();
        MaterialPass(Rendering.MaterialPass.Opaque);
        targets.ResolveDepth(camera);
        if (lighting != null)
        {
            if (!SkipPasses.Contains("deferred"))
                ctx.Deferred.Apply(camera, targets, lighting);
            if (!SkipPasses.Contains("fog"))
                ctx.Deferred.ApplyFog(camera, targets, lighting);
        }
        targets.BindLightBuffer();
        MaterialPass(Rendering.MaterialPass.Translucent);

        // Meshes whose program isn't ready (or failed) get the simple preview shading.
        _materialFallbacks = 0;
        _materialDrawn = drawn.Sum(d => d.Count);
        for (int i = 0; i < models.Count; i++)
        {
            var (model, modelPose, world, visible) = models[i];
            var done = drawn[i];
            int fallbacks = model.Model.Meshes.Count(m => visible(m) && !done.Contains(m));
            _materialFallbacks += fallbacks;
            if (fallbacks > 0)
                ctx.Models.Draw(model.Model, modelPose.Skinning, world, mesh => visible(mesh) && !done.Contains(mesh), camera, ctx.Textures, Vector3.One);
        }
        if (_materialFallbacks > 0)
            targets.ResolveDepth(camera);
    }

    // ---- Lighting ----

    private Models.ModelData? _skyPoseModel;

    /// <summary>The preset's sky model once loaded (ObjectData/&lt;Sky.Name&gt;.szs), or null (none, hidden or loading).</summary>
    private Actor? Sky(GraphicsPreset? preset) => _showSky ? SkyModel(preset) : null;

    /// <summary>The preset's sky model, shown or not (it also lights the area through the stage cube).</summary>
    private Actor? SkyModel(GraphicsPreset? preset)
    {
        if (_lightingSource == LightingSource.Css || preset?.SkyName is not { } name || ActorLoader.FindArchive(ctx.Catalog.RomFs, name) == null)
            return null;
        var load = ctx.LoadActor(name);
        return load.IsCompletedSuccessfully ? load.Result : null;
    }

    private enum LightingSource { Css, Stage, Preset }

    /// <summary>
    /// Debug (<c>OPS_ACTOR_SKIP=deferred,fog,compose</c>): passes of the game lighting to leave out, e.g. to compare the
    /// stage-lit light buffer alone with another renderer.
    /// </summary>
    private static readonly HashSet<string> SkipPasses =
        (Environment.GetEnvironmentVariable("OPS_ACTOR_SKIP") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private const string DefaultLightingStage = "CapWorldHomeStage";

    /// <summary>
    /// Picks the lighting (for scripted captures): "css", "preset:&lt;name&gt;", or "&lt;Stage&gt;[/&lt;area index&gt;]".
    /// </summary>
    public void SetLighting(string spec)
    {
        if (spec.Equals("css", StringComparison.OrdinalIgnoreCase))
            _lightingSource = LightingSource.Css;
        else if (spec.StartsWith("preset:", StringComparison.Ordinal))
            (_lightingSource, _lightingPreset) = (LightingSource.Preset, spec["preset:".Length..]);
        else
        {
            var parts = spec.Split('/');
            (_lightingSource, _lightingStage) = (LightingSource.Stage, parts[0]);
            _lightingArea = parts.Length > 1 && int.TryParse(parts[1], out int area) ? area : 0;
        }
    }

    /// <summary>The preset and base angle the current choice resolves to, handed to the shared lighting.</summary>
    private void ApplyLighting()
    {
        if (ctx.Lighting is not { } lighting || ctx.Graphics is not { } graphics)
            return;
        GraphicsPreset? preset = null;
        var baseAngle = Vector3.Zero;
        if (_lightingSource == LightingSource.Stage)
        {
            var areas = graphics.GetStageAreas(_lightingStage);
            if (areas.Count > 0)
            {
                var area = areas[Math.Clamp(_lightingArea, 0, areas.Count - 1)];
                preset = graphics.GetPreset(area.PresetName);
                baseAngle = area.BaseAngle;
            }
        }
        else if (_lightingSource == LightingSource.Preset && _lightingPreset != null)
        {
            preset = graphics.GetPreset(_lightingPreset);
        }
        lighting.Set(preset, baseAngle);
    }

    private void DrawLighting(Actor actor, float labelW)
    {
        if (ctx.Graphics is not { } graphics)
        {
            Widgets.TextDim(ctx.GraphicsError is { } error ? $"Game lighting unavailable: {error}" : "Game lighting unavailable.");
            return;
        }
        string[] sources = ["Cafe Shader Studio", "Stage area", "Area preset"];
        int source = (int)_lightingSource;
        Widgets.Key("Source", labelW);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##light_source", ref source, sources, sources.Length))
            _lightingSource = (LightingSource)source;
        if (ImGui.IsItemHovered())
            Widgets.Tooltip("Stage area: a stage's graphics area, as the game picks it per area and scenario.\nArea preset: any of the game's presets.\nCafe Shader Studio: its fixed cube and view-space light.");

        if (_lightingSource == LightingSource.Stage)
        {
            Widgets.Key("Stage", labelW);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##light_stage", _lightingStage, ImGuiComboFlags.HeightLarge))
            {
                FilterBox();
                foreach (var stage in graphics.StageNames.Where(Matches))
                    if (ImGui.Selectable(stage, stage == _lightingStage))
                        (_lightingStage, _lightingArea) = (stage, 0);
                ImGui.EndCombo();
            }
            var areas = graphics.GetStageAreas(_lightingStage);
            Widgets.Key("Area", labelW);
            ImGui.SetNextItemWidth(-1);
            static string AreaLabel(GraphicsArea a) => a.AreaName + (a.Suffix.Length > 0 ? $" · {a.Suffix}" : "");
            if (areas.Count == 0)
                Widgets.TextDim("no graphics areas");
            else if (ImGui.BeginCombo("##light_area", AreaLabel(areas[Math.Clamp(_lightingArea, 0, areas.Count - 1)]), ImGuiComboFlags.HeightLarge))
            {
                for (int i = 0; i < areas.Count; i++)
                {
                    if (ImGui.Selectable($"{AreaLabel(areas[i])}##area{i}", i == _lightingArea))
                        _lightingArea = i;
                    if (ImGui.IsItemHovered())
                        Widgets.Tooltip(areas[i].PresetName);
                }
                ImGui.EndCombo();
            }
        }
        else if (_lightingSource == LightingSource.Preset)
        {
            Widgets.Key("Preset", labelW);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##light_preset", _lightingPreset ?? "(choose)", ImGuiComboFlags.HeightLarge))
            {
                FilterBox();
                foreach (var name in graphics.PresetNames.Where(Matches))
                    if (ImGui.Selectable(name, name == _lightingPreset))
                        _lightingPreset = name;
                ImGui.EndCombo();
            }
        }

        if (_lightingSource != LightingSource.Css && ctx.Lighting?.Preset is { } preset)
        {
            Widgets.KeyValue("Preset", preset.Name, labelW);
            var categories = new[] { actor.Body }.Concat(actor.Parts.Select(p => p.Model)).Select(m => m.MaterialCategory).Distinct();
            foreach (string category in categories)
                Widgets.KeyValue(category, preset.Category(category)?.MapName ?? "(no light map)", labelW);
            if (preset.SkyName != null)
            {
                ImGui.Checkbox($"Sky ({preset.SkyName})", ref _showSky);
                if (ImGui.IsItemHovered())
                    Widgets.Tooltip("Draw the area's sky model behind the actor.");
            }
            if (preset.YFog.Enabled)
            {
                bool heightFog = ctx.Lighting.HeightFog;
                if (ImGui.Checkbox("Height fog", ref heightFog))
                    ctx.Lighting.HeightFog = heightFog;
                if (ImGui.IsItemHovered())
                    Widgets.Tooltip($"This area fogs everything below world height {preset.YFog.Start:0}. The preview stands the actor at\nheight 0, so set its elevation to where it stands in the stage.");
                if (heightFog)
                {
                    ImGui.SameLine();
                    ImGui.SetNextItemWidth(-1);
                    float elevation = ctx.Lighting.Elevation;
                    if (ImGui.DragFloat("##elevation", ref elevation, 10, -100000, 100000, "elevation %.0f"))
                        ctx.Lighting.Elevation = elevation;
                }
            }
            if (ctx.Lighting.Error is { } error)
                Widgets.TextColored(Theme.Warning, error);
        }

        void FilterBox()
        {
            ImGui.SetNextItemWidth(-1);
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGuiExt.InputTextWithHint("##light_filter", "filter", ref _lightingFilter, 64);
        }
        bool Matches(string name) => _lightingFilter.Length == 0 || name.Contains(_lightingFilter, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Timeline ----

    private void DrawTimeline(float width)
    {
        ImGui.Dummy(new Vector2(0, Widgets.S(4)));
        var p = _player;
        if (ImGui.Button(p.Playing ? "Pause" : "Play", new Vector2(Widgets.S(64), 0)))
            p.Playing = !p.Playing;
        ImGui.SameLine(0, Widgets.S(4));
        if (ImGui.Button("|<"))
        {
            p.Time = 0;
            p.ClearManual();
        }
        if (ImGui.IsItemHovered()) Widgets.Tooltip("Restart the action");
        ImGui.SameLine(0, Widgets.S(2));
        if (ImGui.Button("<")) { p.Playing = false; p.Time = MathF.Max(0, MathF.Floor(p.Time) - 1); }
        ImGui.SameLine(0, Widgets.S(2));
        if (ImGui.Button(">")) { p.Playing = false; p.Time = MathF.Floor(p.Time) + 1; }
        ImGui.SameLine(0, Widgets.S(10));

        float time = p.Time;
        ImGui.SetNextItemWidth(width - ImGui.GetCursorPosX() + ImGui.GetWindowContentRegionMin().X - Widgets.S(2));
        if (ImGui.SliderFloat("##actor_time", ref time, 0, p.Length, $"%.0f / {p.Length:0}"))
        {
            p.Time = time;
            p.Playing = false;
        }

        bool loop = p.LoopPlayback;
        if (ImGui.Checkbox("Loop", ref loop)) p.LoopPlayback = loop;
        if (ImGui.IsItemHovered()) Widgets.Tooltip(p.AnimationLoops ? "Restart after three loops of the animation." : "Restart after the animation and a short tail.");
        ImGui.SameLine(0, Widgets.S(12));
        ImGui.SetNextItemWidth(Widgets.S(90));
        float speed = p.Speed;
        if (ImGui.SliderFloat("##actor_speed", ref speed, 0.1f, 2f, "%.2fx")) p.Speed = speed;
    }

    // ---- Sidebar ----

    private void DrawSidebar(Actor actor)
    {
        float labelW = Widgets.S(80);
        Widgets.SectionLabel("Actor");
        Widgets.KeyValue("Archive", $"{actor.Name}.szs", labelW);
        Widgets.KeyValue("Effects", actor.EffectTableName is { } t ? $"{t} ({actor.Effects?.Effects.Count ?? 0})" : "none", labelW);
        if (actor.Parts.Count > 0)
            Widgets.KeyValue("Parts", string.Join(", ", actor.Parts.Select(p => p.Name)), labelW);
        foreach (var warning in actor.Warnings.Take(4))
            Widgets.TextColored(Theme.Warning, warning);

        ImGui.Dummy(new Vector2(0, Widgets.S(6)));
        Widgets.SectionLabel("Action");
        DrawActions(actor);

        if (_player.MaterialTypes is { Count: > 0 } materials)
        {
            ImGui.Dummy(new Vector2(0, Widgets.S(4)));
            Widgets.Key("Floor", labelW);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##material", _player.MaterialType ?? "Default"))
            {
                if (ImGui.Selectable("Default", _player.MaterialType == null))
                    _player.SetMaterialType(null);
                foreach (var m in materials)
                    if (ImGui.Selectable(m, _player.MaterialType == m))
                        _player.SetMaterialType(m);
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered()) Widgets.Tooltip("Effects with per-floor variants (sand, water, snow…) use the matching resource.");
        }
        DrawVisibilityStates(actor, labelW);

        ImGui.Dummy(new Vector2(0, Widgets.S(6)));
        Widgets.SectionLabel("Effects");
        DrawEffects(actor);

        ImGui.Dummy(new Vector2(0, Widgets.S(6)));
        Widgets.SectionLabel("Display");
        ImGui.Checkbox("Model", ref _showModel);
        ImGui.SameLine();
        ImGui.Checkbox("Joints", ref _showJoints);
        ImGui.SameLine();
        ImGui.Checkbox("Anchors", ref _showAnchors);
        ImGui.Checkbox("Game materials", ref _gameMaterials);
        if (ImGui.IsItemHovered())
            Widgets.Tooltip("Draw the model with SMO's own material shaders (alRenderMaterial), lit like Cafe Shader Studio:\nits environment cube and directional light. Off: simple preview shading.");
        if (_gameMaterials)
        {
            var load = ctx.MaterialShaders;
            ImGui.SameLine();
            if (!load.IsCompleted)
                Widgets.TextDim("loading shaders…");
            else if (load.IsFaulted)
                Widgets.TextColored(Theme.Error, "unavailable");
            else if (_materialFallbacks > 0)
                Widgets.TextDim($"{_materialFallbacks} mesh(es) compiling or simple");
            if (load.IsFaulted && ImGui.IsItemHovered())
                Widgets.Tooltip(load.Exception?.GetBaseException().Message ?? "");
            if (ctx.Materials.Failures.Count > 0)
            {
                ImGui.SameLine();
                Widgets.Chip($"{ctx.Materials.Failures.Count} failed", Theme.Warning, string.Join("\n", ctx.Materials.Failures.Select(f => $"{f.Key}: {f.Value}").Take(8)));
            }
        }
        bool gameShaders = _renderOptions.UseGameShaders;
        if (ImGui.Checkbox("Game shaders", ref gameShaders)) _renderOptions.UseGameShaders = gameShaders;
        if (ImGui.IsItemHovered()) Widgets.Tooltip("Render effects with the game's particle shaders (otherwise the generic renderer).");
        ImGui.SameLine();
        bool filmic = _renderOptions.Tonemapping == Tonemapping.Aces;
        if (ImGui.Checkbox("Filmic", ref filmic)) _renderOptions.Tonemapping = filmic ? Tonemapping.Aces : Tonemapping.Clamp;
        if (ImGui.IsItemHovered()) Widgets.Tooltip("ACES filmic tone mapping. Off: clamp and sRGB, as Cafe Shader Studio shows models.");
        bool grid = _renderOptions.Grid;
        ImGui.SameLine();
        if (ImGui.Checkbox("Grid", ref grid)) _renderOptions.Grid = grid;
        if (ImGui.Button("Reset camera"))
            _view.Reset();

        ImGui.Dummy(new Vector2(0, Widgets.S(6)));
        Widgets.SectionLabel("Lighting");
        DrawLighting(actor, labelW);

        ImGui.Dummy(new Vector2(0, Widgets.S(6)));
        Widgets.TextWrappedDim("Game materials use SMO's shaders with Cafe Shader Studio's lighting (one environment, no stage lights or shadows). Effect timing follows EffectDataBase; " +
                               "effects without an action are started by game code; fire them with the play button.");
    }

    /// <summary>One picker per model (body, then parts) that has visibility states, e.g. hat on/off or captured.</summary>
    private void DrawVisibilityStates(Actor actor, float labelW)
    {
        foreach (var model in actor.Parts.Select(p => p.Model).Prepend(actor.Body))
        {
            var states = actor.VisibilityStates(model);
            if (states.Count == 0)
                continue;
            string? defaultState = actor.DefaultVisibilityState(model);
            ImGui.PushID(model.ArchiveName);
            ImGui.Dummy(new Vector2(0, Widgets.S(4)));
            Widgets.Key(ReferenceEquals(model, actor.Body) ? "Visibility" : model.ArchiveName, labelW);
            ImGui.SetNextItemWidth(-1);
            string? current = _player.VisibilityState(model);
            if (ImGui.BeginCombo("##visibility", current ?? "Bone defaults"))
            {
                if (ImGui.Selectable("Bone defaults", current == null))
                    _player.SetVisibilityState(model, null);
                foreach (string state in states)
                    if (ImGui.Selectable(state == defaultState ? $"{state}  (default)" : state, current == state))
                        _player.SetVisibilityState(model, state);
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                Widgets.Tooltip($"Bone visibility animations of {model.ArchiveName} that the game sets from code alongside actions\n" +
                                "(hat or cap on, captured…). An action's own visibility animation still overrides the bones it names.");
            ImGui.PopID();
        }
    }

    private void DrawActions(Actor actor)
    {
        var bound = actor.Effects?.Effects.SelectMany(e => e.Actions).GroupBy(a => a.ActionName).ToDictionary(g => g.Key, g => g.Count()) ?? [];
        Widgets.SearchBox("actions_filter", ref _actionFilter, "Filter actions", -1);
        ImGui.Checkbox("Only actions with effects", ref _effectActionsOnly);

        float height = MathF.Min(Widgets.S(220), ImGui.GetTextLineHeightWithSpacing() * 12);
        ImGui.BeginChild("actions", new Vector2(0, height), true);
        foreach (string action in actor.Actions)
        {
            bool hasEffects = bound.TryGetValue(action, out int count);
            if (_effectActionsOnly && !hasEffects)
                continue;
            if (_actionFilter.Length > 0 && !action.Contains(_actionFilter, StringComparison.OrdinalIgnoreCase))
                continue;
            bool animated = actor.Body.DescribeAnimation(action) != null;
            ImGui.PushStyleColor(ImGuiCol.Text, hasEffects ? Theme.Text : Theme.TextDim);
            if (ImGui.Selectable($"{action}##act", action == _player.Action))
                _player.SetAction(action);
            ImGui.PopStyleColor();
            if (hasEffects || !animated)
            {
                ImGui.SameLine();
                Widgets.TextDim(hasEffects ? $"{count} fx" : "");
                if (!animated)
                {
                    ImGui.SameLine();
                    Widgets.TextColored(Theme.TextFaint, "no anim");
                }
            }
        }
        ImGui.EndChild();
    }

    private void DrawEffects(Actor actor)
    {
        if (actor.Effects is not { } table)
        {
            Widgets.TextDim("No EffectDataBase table.");
            return;
        }
        var running = _player.Runs.GroupBy(r => r.Instance.Effect).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var effect in table.Effects)
        {
            ImGui.PushID(effect.Name);
            bool onAction = effect.Actions.Any(a => a.ActionName == _player.Action);
            if (Widgets.IconButton(Icons.Play.Length > 0 ? Icons.Play : ">", "Start this effect now"))
                _player.Fire(effect);
            ImGui.SameLine();
            var color = running.ContainsKey(effect) ? Theme.Gold : onAction ? Theme.Text : Theme.TextDim;
            if (Widgets.Link(effect.Name, color, Describe(effect)))
                ctx.Select(effect);
            if (running.TryGetValue(effect, out var runs))
            {
                ImGui.SameLine();
                Widgets.Chip(runs.Count > 1 ? $"×{runs.Count}" : "on", Theme.Gold);
                if (runs.Any(r => r.JointMissing))
                {
                    ImGui.SameLine();
                    Widgets.Chip("root", Theme.Warning, $"Joint '{runs[0].Joint}' isn't in the skeleton (the game registers it in code); shown at the actor root.");
                }
            }
            ImGui.PopID();
        }
    }

    private static string Describe(ActorEffect effect)
    {
        var lines = new List<string> { string.Join(" + ", effect.Resources.Select(r => r.MaterialType is { } m ? $"{r.ResourceName} ({m})" : r.ResourceName).Distinct()) };
        lines.Add($"Joint: {effect.JointName ?? "root"}" + (effect.PosOffset is { } o ? $", offset {o}" : ""));
        lines.Add(effect.Actions.Count > 0
            ? "Actions: " + string.Join(", ", effect.Actions.Select(a => $"{a.ActionName} @{a.StartFrame}{(a.EndFrame is { } e ? $"–{e}" : "")}{(a.KeepEmitter ? " (keep)" : "")}"))
            : "Started from game code");
        return string.Join("\n", lines);
    }
}
