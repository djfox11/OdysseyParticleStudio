using System.Numerics;
using EffectLibrary.EFT2;
using ImGuiNET;
using OdysseyParticleStudio.Preview;
using OdysseyParticleStudio.Rendering;
using OdysseyParticleStudio.Sim;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.UI;

/// <summary>
/// Effect preview: the simulation rendered with the GL particle renderer (textured, blended, billboarded),
/// an orbit camera, timeline and per-emitter controls. A debug mode draws untextured blobs with ImGui instead.
/// </summary>
public sealed class PreviewPanel(UiContext ctx)
{
    private static readonly Vector4[] EmitterPalette =
    [
        Theme.Teal, Theme.Gold, Theme.Accent, Theme.Blue, Theme.Violet, Theme.Green, Theme.Hex(0xF472B6), Theme.Hex(0x94A3B8),
    ];

    private static readonly string[] BackgroundNames = ["Dark", "Grey", "Sky", "Black", "White"];

    private readonly SimulationPlayer _player = new();
    private readonly ParticleRenderOptions _renderOptions = new();
    private readonly List<EmitterBatch> _batches = [];
    private float _yaw = 0.6f, _pitch = 0.35f, _zoom = 1f;
    private Vector3 _panOffset;
    private bool _debugView;
    private bool _tintByEmitter;
    private bool _showOrigins = true;
    private float _effectScale = 1, _gravityScale = 1;
    private EmitterSetNode? _framedSet;
    private int? _solo;

    public SimulationPlayer Player => _player;
    public ParticleRenderOptions RenderOptions => _renderOptions;

    /// <summary>Shows only the named emitter of the previewed set (as Alt+click does). False if there is none.</summary>
    public bool Solo(string emitterName)
    {
        var emitter = _player.Simulation?.Emitters.FirstOrDefault(e => e.Definition.Name == emitterName);
        _solo = emitter?.Index;
        return emitter != null;
    }

    /// <param name="focus">An emitter to highlight (others are dimmed), or null.</param>
    public void Draw(EmitterSetNode set, EmitterNode? focus)
    {
        _player.Show(set);
        if (!ReferenceEquals(_framedSet, set))
        {
            _framedSet = set;
            _panOffset = Vector3.Zero;
            _zoom = 1;
            _solo = null;
        }

        _player.Update(ImGui.GetIO().DeltaTime);
        _player.Evaluate();

        float sideW = MathF.Min(Widgets.S(260), ImGui.GetContentRegionAvail().X * 0.32f);
        float timelineH = ImGui.GetFrameHeightWithSpacing() * 2 + Widgets.S(10);

        ImGui.BeginGroup();
        var viewSize = new Vector2(ImGui.GetContentRegionAvail().X - sideW - Widgets.S(8), ImGui.GetContentRegionAvail().Y - timelineH);
        DrawViewport(Vector2.Max(viewSize, new Vector2(64)), focus);
        DrawTimeline(viewSize.X);
        ImGui.EndGroup();

        ImGui.SameLine(0, Widgets.S(8));
        ImGui.BeginChild("preview_side", new Vector2(sideW, 0), false);
        DrawSidebar(focus);
        ImGui.EndChild();
    }

    // ---- Viewport ----

    private ParticleCamera BuildCamera(Vector2 size, out float distance)
    {
        var (center, radius) = _player.Bounds;
        distance = radius * 2.6f * _zoom;
        var eyeDir = new Vector3(MathF.Cos(_pitch) * MathF.Sin(_yaw), MathF.Sin(_pitch), MathF.Cos(_pitch) * MathF.Cos(_yaw));
        var target = center + _panOffset;
        var eye = target + eyeDir * distance;
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);
        float near = MathF.Max(distance * 0.01f, 0.1f), far = distance * 20;
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4, size.X / size.Y, near, far);
        var forward = -eyeDir;
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        return new ParticleCamera(view, proj, eye, right, up, forward, near, far);
    }

    private void DrawViewport(Vector2 size, EmitterNode? focus)
    {
        var min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##viewport", size);
        bool hovered = ImGui.IsItemHovered();
        bool active = ImGui.IsItemActive();
        var io = ImGui.GetIO();
        var max = min + size;

        // Camera: left-drag orbits, right/middle-drag pans, wheel zooms.
        if (active && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            _yaw -= io.MouseDelta.X * 0.008f;
            _pitch = Math.Clamp(_pitch + io.MouseDelta.Y * 0.008f, -1.45f, 1.45f);
        }
        if (hovered && io.MouseWheel != 0)
            _zoom = Math.Clamp(_zoom * MathF.Pow(0.88f, io.MouseWheel), 0.05f, 20f);
        var camera = BuildCamera(size, out float distance);
        if (hovered && (ImGui.IsMouseDragging(ImGuiMouseButton.Right) || ImGui.IsMouseDragging(ImGuiMouseButton.Middle)))
            _panOffset += (-camera.Right * io.MouseDelta.X + camera.Up * io.MouseDelta.Y) * (distance / size.Y * 1.1f);

        var viewProj = camera.ViewProjection;
        bool Project(Vector3 p, out Vector2 screen, out float w)
        {
            var clip = Vector4.Transform(new Vector4(p, 1), viewProj);
            w = clip.W;
            screen = default;
            if (w <= 1e-3f)
                return false;
            screen = min + new Vector2((clip.X / w + 1) * 0.5f * size.X, (1 - clip.Y / w) * 0.5f * size.Y);
            return true;
        }

        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(min, max, true);
        int focusIndex = focus == null || focus.IsChild ? -1 : focus.Index;

        if (_debugView)
            DrawDebugParticles(dl, min, max, camera, Project, focusIndex);
        else
        {
            BuildBatches(camera, focusIndex);
            _renderOptions.GridSpacing = GridSpacing(_player.Bounds.Radius);
            ctx.ParticleRenderer.Render(_batches, camera, (int)size.X, (int)size.Y, _renderOptions, _player.Frame);
            // GL framebuffers are bottom-up; flip V for ImGui.
            dl.AddImageRounded((IntPtr)ctx.ParticleRenderer.OutputTexture, min, max, new Vector2(0, 1), new Vector2(1, 0), 0xFFFFFFFF, Widgets.S(6));
        }

        if (_showOrigins && _player.Simulation != null)
        {
            foreach (var emitter in _player.Simulation.Emitters)
            {
                if (!IsVisible(emitter.Index))
                    continue;
                if (Project(emitter.StateAt(_player.Frame).Transform.Translation, out var s, out _))
                    dl.AddCircle(s, Widgets.S(5), Theme.U32(EmitterPalette[emitter.Index % EmitterPalette.Length]), 16, Widgets.S(1.5f));
            }
        }

        string overlay = $"frame {_player.Frame:0}  ·  {_player.Particles.Count:N0} particles  ·  sim {_player.LastEvaluateTime.TotalMilliseconds:0.0} ms";
        if (!_debugView)
            overlay += $"  ·  {ctx.ParticleRenderer.LastStats.Draws} draws" +
                       (_renderOptions.UseGameShaders ? $" ({ctx.ParticleRenderer.LastStats.GameShaderDraws} game shader)" : "");
        dl.AddText(min + new Vector2(Widgets.S(10), Widgets.S(8)), Theme.U32(Theme.WithAlpha(Theme.Text, 0.75f)), overlay);
        if (!_debugView && ctx.ParticleRenderer.LastStats.SkippedDistortion > 0)
            dl.AddText(min + new Vector2(Widgets.S(10), Widgets.S(8) + ImGui.GetTextLineHeightWithSpacing()), Theme.U32(Theme.TextFaint),
                $"{ctx.ParticleRenderer.LastStats.SkippedDistortion} distortion emitter(s) hidden");
        dl.AddText(new Vector2(min.X + Widgets.S(10), max.Y - ImGui.GetTextLineHeight() - Widgets.S(8)), Theme.U32(Theme.WithAlpha(Theme.Text, 0.4f)),
            "drag: orbit · right-drag: pan · wheel: zoom");
        dl.AddRect(min, max, Theme.U32(Theme.Border), Widgets.S(6));
        dl.PopClipRect();
    }

    private bool IsVisible(int emitter) => _solo is { } s ? s == emitter : !_player.HiddenEmitters.Contains(emitter);

    /// <summary>Groups the evaluated particles by emitter and packs them into GPU instance data.</summary>
    private void BuildBatches(ParticleCamera camera, int focusIndex)
    {
        _batches.Clear();
        if (_player.Simulation is { } sim)
            BatchBuilder.Add(_batches, sim, _player.Particles, _player.Frame, camera.Position, ctx.Textures, IsVisible, focusIndex);
    }

    private static float GridSpacing(float radius) => MathF.Pow(10, MathF.Floor(MathF.Log10(MathF.Max(radius, 1) / 2)));

    // ---- Debug view (ImGui draw list) ----

    private delegate bool ProjectFn(Vector3 p, out Vector2 screen, out float w);

    private void DrawDebugParticles(ImDrawListPtr dl, Vector2 min, Vector2 max, ParticleCamera camera, ProjectFn project, int focusIndex)
    {
        var size = max - min;
        dl.AddRectFilledMultiColor(min, max, Theme.U32(Theme.Hex(0x1A1E26)), Theme.U32(Theme.Hex(0x1A1E26)), Theme.U32(Theme.Hex(0x0E1014)), Theme.U32(Theme.Hex(0x0E1014)));
        DrawDebugGrid(dl, GridSpacing(_player.Bounds.Radius), project);

        var particles = _player.Particles;
        var order = Enumerable.Range(0, particles.Count)
            .OrderByDescending(i => Vector3.DistanceSquared(particles[i].Position, camera.Position))
            .ToList();
        float pixelsPerUnitAtW1 = camera.Projection.M22 * size.Y * 0.5f;

        int drawn = 0;
        foreach (int i in order)
        {
            var p = particles[i];
            if (!IsVisible(p.Emitter) || !project(p.Position, out var s, out float w))
                continue;
            float alpha = Math.Clamp(p.Color0.W, 0, 1);
            if (alpha < 0.01f)
                continue;
            var tint = EmitterPalette[p.Emitter % EmitterPalette.Length];
            var rgb = _tintByEmitter ? new Vector3(tint.X, tint.Y, tint.Z) : Vector3.Clamp(new Vector3(p.Color0.X, p.Color0.Y, p.Color0.Z), Vector3.Zero, Vector3.One);
            if (focusIndex >= 0 && p.Emitter != focusIndex)
                alpha *= 0.15f;
            var half = new Vector2(MathF.Abs(p.Scale.X), MathF.Abs(p.Scale.Y)) * 0.5f * pixelsPerUnitAtW1 / w;
            half = Vector2.Clamp(half, new Vector2(0.75f), new Vector2(size.Y));
            DrawSoftEllipse(dl, s, half, p.Rotation.Z, rgb, alpha);
            if (++drawn >= 30_000)
                break;
        }
    }

    /// <summary>A rotated ellipse with a cheap two-layer falloff, approximating a soft particle texture.</summary>
    private static void DrawSoftEllipse(ImDrawListPtr dl, Vector2 center, Vector2 half, float rotation, Vector3 rgb, float alpha)
    {
        int segments = Math.Clamp((int)(MathF.Max(half.X, half.Y) / 3), 6, 28);
        Span<Vector2> points = stackalloc Vector2[segments];
        float c = MathF.Cos(rotation), s = MathF.Sin(rotation);
        void Fill(Span<Vector2> pts, float radiusScale, float a)
        {
            for (int i = 0; i < pts.Length; i++)
            {
                float t = i * MathF.Tau / pts.Length;
                float x = MathF.Cos(t) * half.X * radiusScale, y = MathF.Sin(t) * half.Y * radiusScale;
                pts[i] = center + new Vector2(x * c - y * s, x * s + y * c);
            }
            dl.AddConvexPolyFilled(ref pts[0], pts.Length, Theme.U32(new Vector4(rgb, a)));
        }
        Fill(points, 1f, alpha * 0.22f);
        Fill(points, 0.55f, alpha * 0.38f);
    }

    private static void DrawDebugGrid(ImDrawListPtr dl, float spacing, ProjectFn project)
    {
        const int lines = 10;
        float extent = spacing * lines;
        uint minor = Theme.U32(Theme.WithAlpha(Theme.Text, 0.06f));
        for (int i = -lines; i <= lines; i++)
        {
            float o = i * spacing;
            uint col = i == 0 ? Theme.U32(Theme.WithAlpha(Theme.Text, 0.16f)) : minor;
            if (project(new Vector3(o, 0, -extent), out var a, out _) && project(new Vector3(o, 0, extent), out var b, out _))
                dl.AddLine(a, b, col);
            if (project(new Vector3(-extent, 0, o), out a, out _) && project(new Vector3(extent, 0, o), out b, out _))
                dl.AddLine(a, b, col);
        }
    }

    // ---- Timeline ----

    private void DrawTimeline(float width)
    {
        ImGui.Dummy(new Vector2(0, Widgets.S(4)));
        var p = _player;
        if (ImGui.Button(p.Playing ? "Pause" : "Play", new Vector2(Widgets.S(64), 0)))
            p.Playing = !p.Playing;
        ImGui.SameLine(0, Widgets.S(4));
        if (ImGui.Button("|<")) p.Frame = 0;
        if (ImGui.IsItemHovered()) Widgets.Tooltip("Restart");
        ImGui.SameLine(0, Widgets.S(2));
        if (ImGui.Button("<")) p.Step(-1);
        if (ImGui.IsItemHovered()) Widgets.Tooltip("Previous frame");
        ImGui.SameLine(0, Widgets.S(2));
        if (ImGui.Button(">")) p.Step(1);
        if (ImGui.IsItemHovered()) Widgets.Tooltip("Next frame");
        ImGui.SameLine(0, Widgets.S(10));

        float frame = p.Frame;
        ImGui.SetNextItemWidth(width - ImGui.GetCursorPosX() + ImGui.GetWindowContentRegionMin().X - Widgets.S(2));
        if (ImGui.SliderFloat("##frame", ref frame, 0, p.Length, $"%.0f / {p.Length:0}"))
        {
            p.Frame = frame;
            p.Playing = false;
        }

        bool loop = p.Loop;
        if (ImGui.Checkbox("Loop", ref loop)) p.Loop = loop;
        ImGui.SameLine(0, Widgets.S(12));
        ImGui.SetNextItemWidth(Widgets.S(90));
        float speed = p.Speed;
        if (ImGui.SliderFloat("##speed", ref speed, 0.1f, 4f, "%.2fx", ImGuiSliderFlags.Logarithmic))
            p.Speed = speed;
        if (ImGui.IsItemHovered()) Widgets.Tooltip("Playback speed (1x = 60 frames per second)");
        if (p.IsContinuous)
        {
            ImGui.SameLine(0, Widgets.S(12));
            ImGui.SetNextItemWidth(Widgets.S(110));
            float len = p.ContinuousLength;
            if (ImGui.DragFloat("##looplen", ref len, 5, 30, 6000, "loop %.0f f"))
                p.ContinuousLength = len;
            if (ImGui.IsItemHovered()) Widgets.Tooltip("This effect emits continuously; choose how long the timeline is.");
        }
        ImGui.SameLine(0, Widgets.S(12));
        if (ImGui.Button("Re-roll seed"))
            p.Reseed();
        if (ImGui.IsItemHovered()) Widgets.Tooltip($"Seed {p.Seed}. The game's random generator isn't reproduced; this re-rolls the random values.");
    }

    // ---- Sidebar ----

    private void DrawSidebar(EmitterNode? focus)
    {
        var sim = _player.Simulation;
        if (sim == null)
            return;

        Widgets.SectionLabel("Emitters");
        var counts = new int[sim.Emitters.Count];
        foreach (var particle in _player.Particles)
            counts[particle.Emitter]++;

        foreach (var emitter in sim.Emitters)
        {
            ImGui.PushID(emitter.Index);
            bool visible = !_player.HiddenEmitters.Contains(emitter.Index);
            var color = EmitterPalette[emitter.Index % EmitterPalette.Length];
            ImGui.PushStyleColor(ImGuiCol.CheckMark, color);
            if (ImGui.Checkbox("##vis", ref visible))
            {
                if (visible) _player.HiddenEmitters.Remove(emitter.Index);
                else _player.HiddenEmitters.Add(emitter.Index);
            }
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) Widgets.Tooltip("Show / hide. Alt+click to solo.");
            if (ImGui.IsItemClicked() && ImGui.GetIO().KeyAlt)
                _solo = _solo == emitter.Index ? null : emitter.Index;
            ImGui.SameLine();

            var def = emitter.Definition;
            bool isFocus = focus != null && ReferenceEquals(focus.Emitter, def.Node.Emitter);
            bool soloed = _solo == emitter.Index;
            var nameColor = _solo != null && !soloed ? Theme.TextFaint : isFocus ? Theme.Accent : color;
            if (Widgets.Link(def.Name, nameColor, Describe(emitter)))
                ctx.Select(def.Node);
            ImGui.SameLine();
            Widgets.TextDim(counts[emitter.Index].ToString());
            if (soloed)
            {
                ImGui.SameLine();
                Widgets.Chip("solo", Theme.Gold);
            }
            if (!_debugView && _renderOptions.UseGameShaders && ctx.ParticleRenderer.Status.TryGetValue(def.Node, out var status))
            {
                ImGui.SameLine();
                RenderStatusChip(status);
            }
            if (def.Data.Combiner?.ShaderType == 1)
            {
                ImGui.SameLine();
                Widgets.Chip("distortion", Theme.Violet, "Screen-space distortion; hidden unless \"Show distortion\" is on.");
            }
            if (def.Limitations.Count > 0)
            {
                ImGui.SameLine();
                Widgets.TextColored(Theme.Warning, Icons.Warning.Length > 0 ? Icons.Warning : "!");
                if (ImGui.IsItemHovered())
                    Widgets.Tooltip(string.Join("\n", def.Limitations));
            }
            ImGui.PopID();
        }
        if (_solo != null && ImGui.SmallButton("Clear solo"))
            _solo = null;

        ImGui.Dummy(new Vector2(0, Widgets.S(6)));
        Widgets.SectionLabel("Display");
        float labelW = Widgets.S(84);
        if (!_debugView)
        {
            Widgets.Key("Background", labelW);
            ImGui.SetNextItemWidth(-1);
            int bg = (int)_renderOptions.Background;
            if (ImGui.Combo("##bg", ref bg, BackgroundNames, BackgroundNames.Length))
                _renderOptions.Background = (BackgroundPreset)bg;
            Widgets.Key("Exposure", labelW);
            ImGui.SetNextItemWidth(-1);
            float exposure = _renderOptions.Exposure;
            if (ImGui.SliderFloat("##exposure", ref exposure, 0.1f, 8f, "%.2f", ImGuiSliderFlags.Logarithmic))
                _renderOptions.Exposure = exposure;
            bool grid = _renderOptions.Grid;
            if (ImGui.Checkbox("Grid", ref grid)) _renderOptions.Grid = grid;
            bool gameShaders = _renderOptions.UseGameShaders;
            if (ImGui.Checkbox("Game shaders", ref gameShaders)) _renderOptions.UseGameShaders = gameShaders;
            if (ImGui.IsItemHovered()) Widgets.Tooltip("Render with the game's own shaders, translated from the BNSH and compiled for OpenGL.\nEmitters whose shader isn't ready or fails fall back to the generic renderer.");
            if (gameShaders && ctx.ParticleRenderer.PendingShaders > 0)
            {
                ImGui.SameLine();
                Widgets.TextDim($"compiling {ctx.ParticleRenderer.PendingShaders}…");
            }
            bool distortion = _renderOptions.ShowDistortion;
            if (ImGui.Checkbox("Show distortion", ref distortion)) _renderOptions.ShowDistortion = distortion;
            if (ImGui.IsItemHovered()) Widgets.Tooltip("Distortion emitters refract the scene behind them; the generic renderer can only draw them as plain particles.");
        }
        else
        {
            ImGui.Checkbox("Tint by emitter", ref _tintByEmitter);
        }
        ImGui.Checkbox("Emitter origins", ref _showOrigins);
        ImGui.Checkbox("Debug view", ref _debugView);
        if (ImGui.IsItemHovered()) Widgets.Tooltip("Draw untextured blobs instead of rendering (useful to see the raw simulation).");
        if (ImGui.Button("Reset camera"))
        {
            _yaw = 0.6f;
            _pitch = 0.35f;
            _zoom = 1;
            _panOffset = Vector3.Zero;
        }

        ImGui.Dummy(new Vector2(0, Widgets.S(6)));
        Widgets.SectionLabel("Overrides");
        Widgets.Key("Effect scale", labelW);
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderFloat("##scale", ref _effectScale, 0.1f, 10f, "%.2fx", ImGuiSliderFlags.Logarithmic);
        Widgets.Key("Gravity", labelW);
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderFloat("##gravity", ref _gravityScale, 0f, 4f, "%.2fx");
        if (ImGui.IsItemDeactivatedAfterEdit() || !ImGui.IsAnyItemActive())
            _player.SetOverrides(_effectScale, _gravityScale);
        if ((_effectScale != 1 || _gravityScale != 1) && ImGui.SmallButton("Reset overrides"))
        {
            _effectScale = 1;
            _gravityScale = 1;
        }

        ImGui.Dummy(new Vector2(0, Widgets.S(6)));
        Widgets.SectionLabel("Effect");
        Widgets.KeyValue("Length", sim.EndFrame is { } end ? $"{end:0} frames" : "continuous", labelW);
        Widgets.KeyValue("Alive", $"{_player.Particles.Count:N0}", labelW);
        Widgets.KeyValue("Emitted", $"{sim.Emitters.Sum(e => e.EmittedBy(_player.Frame)):N0}", labelW);

        ImGui.Dummy(new Vector2(0, Widgets.S(6)));
        Widgets.TextWrappedDim(_debugView
            ? "Debug view: untextured blobs coloured by colour 0 × alpha 0 and sized by scale."
            : _renderOptions.UseGameShaders
                ? "Game shaders: each emitter is drawn with its own shader from the game. Scene inputs (lighting, environment, depth) are neutral preview stand-ins."
                : "Generic renderer: textures, combiner, blend, billboard types and UV animation approximate the game's shaders.");
    }

    private static void RenderStatusChip(EmitterRenderStatus status)
    {
        if (status.UsedGameShader)
            Widgets.Chip("game", Theme.Teal, "Drawn with the game's shader.");
        else if (status.State is GameShaderState.Translating or GameShaderState.Compiling)
            Widgets.Chip("…", Theme.TextDim, "The game's shader is still being translated; drawn with the generic renderer meanwhile.");
        else
            Widgets.Chip("generic", Theme.Warning, "The game's shader couldn't be used; drawn with the generic renderer.\n" + (status.Error ?? status.State.ToString()));
    }

    private static string Describe(IEmitterSimulation emitter)
    {
        var d = emitter.Definition;
        var e = d.Data.Emission;
        string emission = emitter is ChildEmitterSimulation child
            ? $"child of {child.Parent.Definition.Name}: from {e.Timing}% of each parent particle's life, " +
              (e.isOneTime ? $"for {e.Duration} f" : "until it dies") + $", every {d.IntervalPeriod} f"
            : d.IsFinite
                ? $"finite: frames {d.StartFrame}–{d.StartFrame + d.EmitDuration}, every {d.IntervalPeriod} f"
                : $"continuous from frame {d.StartFrame}, every {d.IntervalPeriod} f";
        return $"{d.Name}\n{emission}, rate {d.Rate:0.##}\nlife {d.Life:0}{(d.LifeRandom > 0 ? $" (−{d.LifeRandom:P0})" : "")} · {d.Shape} · {d.Calc} calc · follow {d.Follow}\nbillboard {d.Data.ParticleData.BillboardType} · blend {d.Data.RenderState.BlendType} · colour process {d.Data.Combiner?.ColorCombinerProcess}";
    }
}
