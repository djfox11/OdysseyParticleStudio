using System.Numerics;
using ImGuiNET;
using OdysseyParticleStudio.Rendering;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.UI;

/// <summary>
/// The static window layout: menu bar, then Browser | Workspace | Inspector panels separated by draggable
/// gutters, and a status bar. Panels are child regions of one full-window host, so nothing floats or docks.
/// </summary>
public sealed class MainLayout : IDisposable
{
    private readonly AppState _state;
    private readonly StartupOptions _options;
    private readonly AppWindow _window;
    private readonly UiContext _ctx;
    private readonly BrowserPanel _browser;
    private readonly WorkspacePanel _workspace;
    private readonly InspectorPanel _inspector;
    private readonly WelcomeView _welcome;
    private bool _startupApplied;
    private bool _showAbout;
    private float? _pendingFrame;
    private string? _pendingSolo;
    private float? _pendingActorFrame;
    private string? _pendingAction, _pendingFire;
    private readonly string _renderer;

    public MainLayout(AppState state, StartupOptions options, AppWindow window)
    {
        _state = state;
        _options = options;
        _window = window;
        _ctx = new UiContext(state, new TextureCache(), new PrimitivePreview(), new ParticleRenderer());
        _browser = new BrowserPanel(_ctx);
        _workspace = new WorkspacePanel(_ctx);
        _inspector = new InspectorPanel(_ctx);
        _welcome = new WelcomeView(state);
        _renderer = GL.GetString(StringName.Renderer) ?? "OpenGL";
        state.Loaded += catalog =>
        {
            _ctx.Textures.Clear();
            _ctx.ClearActors();
            // Scripted runs (captures, shader checks) skip the background compile so it doesn't compete with them.
            if (state.Config.PrecompileShaders && options.CapturePath == null && options.ShaderCheck == null)
                _ctx.ParticleRenderer.GameShaders.StartWarmup(catalog, window.CreateSharedContext, window.WindowInfo);
        };
    }

    /// <summary>True once the catalog is loaded, startup options applied and textures finished streaming.</summary>
    /// <summary>One line per emitter drawn last frame: which renderer drew it, or why the game shader wasn't used.</summary>
    public IEnumerable<string> DescribeRenderStatus() =>
        _ctx.ParticleRenderer.Status.Select(kv =>
            $"{kv.Key.Path}: {(kv.Value.UsedGameShader ? "game shader" : $"generic ({kv.Value.State}{(kv.Value.Error != null ? ": " + kv.Value.Error : "")})")}")
        .Concat(_workspace.Actor.MaterialStatus is { } materials ? [materials] : []);

    public ViewportCapture? LastViewport => _ctx.LastViewport;

    public bool IsIdle => _state.Status == LoadStatus.Loaded && _startupApplied && _ctx.Textures.PendingCount == 0 && !_ctx.HasPendingWork && _ctx.ParticleRenderer.PendingShaders == 0;

    public void Draw(int width, int height)
    {
        ApplyStartupOptions();
        if (_pendingFrame is { } f && _workspace.Preview.Player.Simulation != null)
        {
            // Applied once the preview has created its simulation.
            _workspace.Preview.Player.Frame = f;
            _workspace.Preview.Player.Playing = false;
            _pendingFrame = null;
        }
        if (_workspace.Actor.Player.Actor is { } actor && (_pendingAction != null || _pendingFire != null || _pendingActorFrame != null))
        {
            // Applied once the actor has loaded: action, then an effect fired by hand at frame 0, then the frame.
            var player = _workspace.Actor.Player;
            if (_pendingAction != null)
            {
                if (actor.Actions.Contains(_pendingAction)) player.SetAction(_pendingAction);
                else Console.Error.WriteLine($"--action: {actor.Name} has no action '{_pendingAction}'");
                _pendingAction = null;
            }
            if (_pendingFire != null)
            {
                player.Time = 0;
                if (actor.Effects?.Effects.FirstOrDefault(e => e.Name == _pendingFire) is { } effect) player.Fire(effect);
                else Console.Error.WriteLine($"--fire: {actor.Name} has no effect '{_pendingFire}'");
                _pendingFire = null;
            }
            if (_pendingActorFrame is { } actorFrame)
            {
                player.Time = actorFrame;
                player.Playing = false;
                _pendingActorFrame = null;
            }
        }
        if (_pendingSolo is { } solo && _workspace.Preview.Player.Simulation != null)
        {
            if (!_workspace.Preview.Solo(solo))
                Console.Error.WriteLine($"--solo: no emitter named '{solo}' in the previewed set");
            _pendingSolo = null;
        }
        _ctx.ParticleRenderer.GameShaders.Pump();
        HandleShortcuts();

        float menuHeight = DrawMenuBar();
        float statusHeight = MathF.Round(ImGui.GetTextLineHeight() + Widgets.S(10));

        ImGui.SetNextWindowPos(new Vector2(0, menuHeight));
        ImGui.SetNextWindowSize(new Vector2(width, height - menuHeight));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Widgets.S(8), Widgets.S(6)));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.Background);
        ImGui.Begin("##host", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings
                              | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar();

        var origin = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        float panelH = avail.Y - statusHeight;

        if (_state.Status == LoadStatus.Loaded && _state.Catalog != null)
            DrawPanels(origin, new Vector2(avail.X, panelH));
        else
            _welcome.Draw(origin, new Vector2(avail.X, panelH));

        ImGui.SetCursorScreenPos(new Vector2(origin.X, origin.Y + panelH));
        DrawStatusBar(avail.X, statusHeight);
        ImGui.End();

        DrawAbout();
    }

    private void DrawPanels(Vector2 origin, Vector2 size)
    {
        var config = _state.Config;
        float gutter = Widgets.S(6);
        float minPanel = Widgets.S(220);
        float browserW = Math.Clamp(config.BrowserWidth * Widgets.Scale, minPanel, size.X * 0.45f);
        float inspectorW = Math.Clamp(config.InspectorWidth * Widgets.Scale, minPanel, size.X * 0.45f);
        float centerW = MathF.Max(minPanel, size.X - browserW - inspectorW - gutter * 2);

        ImGui.SetCursorScreenPos(origin);
        Panel("browser", new Vector2(browserW, size.Y), _browser.Draw);
        ImGui.SameLine(0, 0);
        if (Splitter("split_left", gutter, size.Y, out float dx))
            config.BrowserWidth = Math.Clamp((browserW + dx) / Widgets.Scale, 200, 900);
        ImGui.SameLine(0, 0);
        Panel("workspace", new Vector2(centerW, size.Y), _workspace.Draw);
        ImGui.SameLine(0, 0);
        if (Splitter("split_right", gutter, size.Y, out dx))
            config.InspectorWidth = Math.Clamp((inspectorW - dx) / Widgets.Scale, 200, 900);
        ImGui.SameLine(0, 0);
        Panel("inspector", new Vector2(inspectorW, size.Y), _inspector.Draw);
    }

    private static void Panel(string id, Vector2 size, Action draw)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Panel);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Widgets.S(10), Widgets.S(8)));
        bool visible = ImGui.BeginChild(id, size, false, ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        if (visible)
            draw();
        ImGui.EndChild();
    }

    /// <summary>A vertical gutter that can be dragged; returns true with the horizontal delta while dragging.</summary>
    private static bool Splitter(string id, float width, float height, out float delta)
    {
        ImGui.InvisibleButton(id, new Vector2(width, height));
        bool active = ImGui.IsItemActive();
        bool hovered = ImGui.IsItemHovered();
        if (hovered || active)
        {
            var min = ImGui.GetItemRectMin();
            float x = min.X + width * 0.5f;
            ImGui.GetWindowDrawList().AddLine(new Vector2(x, min.Y + Widgets.S(8)), new Vector2(x, min.Y + height - Widgets.S(8)),
                Theme.U32(active ? Theme.Accent : Theme.FrameActive), Widgets.S(2));
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
        }
        delta = active ? ImGui.GetIO().MouseDelta.X : 0;
        return active && delta != 0;
    }

    private float DrawMenuBar()
    {
        float height = 0;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(Widgets.S(10), Widgets.S(6)));
        if (ImGui.BeginMainMenuBar())
        {
            Widgets.TextColored(Theme.Accent, Icons.Layers);
            ImGui.SameLine();
            ImGui.PushFont(Fonts.Semibold);
            ImGui.TextUnformatted("Odyssey Particle Studio");
            ImGui.PopFont();
            ImGui.Dummy(new Vector2(Widgets.S(8), 0));

            if (ImGui.BeginMenu("File"))
            {
                if (ImGui.MenuItem("Change romfs folder…"))
                    _state.UnloadForSetup();
                if (ImGui.MenuItem("Reload", "F5", false, _state.Config.RomFsPath != null && _state.Status != LoadStatus.Loading))
                    _state.BeginLoad(_state.Config.RomFsPath);
                ImGui.Separator();
                if (ImGui.MenuItem("Exit", "Alt+F4"))
                    _window.Exit();
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("Go"))
            {
                if (ImGui.MenuItem("Back", "Alt+Left", false, _state.CanGoBack)) _state.GoBack();
                if (ImGui.MenuItem("Forward", "Alt+Right", false, _state.CanGoForward)) _state.GoForward();
                ImGui.Separator();
                if (ImGui.MenuItem("Dashboard", "Esc", false, _state.Selected != null)) _state.Select(null);
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("View"))
            {
                foreach (var scale in new[] { 0.85f, 1f, 1.15f, 1.3f, 1.5f })
                    if (ImGui.MenuItem($"UI scale {scale * 100:0}%", null, MathF.Abs(_state.Config.UiScale - scale) < 0.01f))
                    {
                        _state.Config.UiScale = scale;
                        _state.Config.Save();
                    }
                ImGui.Separator();
                bool annotated = _state.Config.ShowAnnotatedShaders;
                if (ImGui.MenuItem("Reflection names in shaders", null, ref annotated))
                {
                    _state.Config.ShowAnnotatedShaders = annotated;
                    _state.Config.Save();
                }
                var shaders = _ctx.ParticleRenderer.GameShaders;
                bool precompile = _state.Config.PrecompileShaders;
                if (ImGui.MenuItem("Precompile game shaders in background", null, ref precompile, shaders.CanCacheToDisk))
                {
                    _state.Config.PrecompileShaders = precompile;
                    _state.Config.Save();
                    if (!precompile) shaders.StopWarmup();
                    else if (_state.Catalog is { } catalog) shaders.StartWarmup(catalog, _window.CreateSharedContext, _window.WindowInfo);
                }
                if (ImGui.IsItemHovered())
                    Widgets.Tooltip(shaders.CanCacheToDisk
                        ? "Compiles every effect's shader once, in the background, and caches it on disk so effects preview without a pause."
                        : "The graphics driver doesn't support saving compiled shaders.");
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("Help"))
            {
                if (ImGui.MenuItem("About")) _showAbout = true;
                ImGui.EndMenu();
            }

            // Back / forward on the right of the menu bar.
            float right = ImGui.GetWindowWidth() - Widgets.S(84);
            ImGui.SameLine(right);
            if (Widgets.IconButton(Icons.Back.Length > 0 ? Icons.Back : "<", "Back (Alt+Left)", _state.CanGoBack, "nav_back")) _state.GoBack();
            ImGui.SameLine(0, Widgets.S(2));
            if (Widgets.IconButton(Icons.Forward.Length > 0 ? Icons.Forward : ">", "Forward (Alt+Right)", _state.CanGoForward, "nav_fwd")) _state.GoForward();

            height = ImGui.GetWindowHeight();
            ImGui.EndMainMenuBar();
        }
        ImGui.PopStyleVar();
        return height;
    }

    private void DrawStatusBar(float width, float height)
    {
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        float textY = p.Y + (height - ImGui.GetTextLineHeight()) * 0.5f;

        string left = _state.Status switch
        {
            LoadStatus.Loading => _state.StatusMessage,
            LoadStatus.Failed => _state.LoadError ?? "Load failed",
            LoadStatus.Loaded => _state.StatusMessage,
            _ => "No romfs loaded",
        };
        var leftColor = _state.Status == LoadStatus.Failed ? Theme.Error : Theme.TextDim;
        dl.AddText(new Vector2(p.X + Widgets.S(4), textY), Theme.U32(leftColor), left);

        var parts = new List<string>();
        if (_ctx.Textures.PendingCount > 0)
            parts.Add($"decoding {_ctx.Textures.PendingCount} textures");
        var (shadersDone, shadersTotal) = _ctx.ParticleRenderer.GameShaders.WarmupProgress;
        if (shadersTotal > 0 && shadersDone < shadersTotal)
            parts.Add($"caching shaders {shadersDone:N0} / {shadersTotal:N0}");
        if (_state.Catalog is { } c)
            parts.Add($"{c.Resources.Sum(r => r.EmitterSets.Count):N0} sets · {c.Resources.Sum(r => r.EmitterCount):N0} emitters");
        parts.Add(_renderer);
        parts.Add($"{ImGui.GetIO().Framerate:0} fps");
        string rightText = string.Join("   ·   ", parts);
        float w = ImGui.CalcTextSize(rightText).X;
        dl.AddText(new Vector2(p.X + width - w - Widgets.S(4), textY), Theme.U32(Theme.TextFaint), rightText);
        ImGui.Dummy(new Vector2(width, height));
    }

    private void DrawAbout()
    {
        if (_showAbout)
        {
            ImGui.OpenPopup("About Odyssey Particle Studio");
            _showAbout = false;
        }
        var center = ImGui.GetIO().DisplaySize * 0.5f;
        ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new Vector2(Widgets.S(520), 0));
        bool open = true;
        if (ImGui.BeginPopupModal("About Odyssey Particle Studio", ref open, ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove))
        {
            Widgets.TextWrappedDim("A viewer for Super Mario Odyssey's nn::vfx particle effects (VFXB / .ptcl).");
            ImGui.Dummy(new Vector2(0, Widgets.S(6)));
            Widgets.SectionLabel("Built on");
            ImGui.BulletText("EffectLibrary, ShaderLibrary, Cafe Shader Studio: KillzXGaming");
            ImGui.BulletText("Ryujinx.Graphics.Shader: Ryujinx team (MIT)");
            ImGui.BulletText("Dear ImGui / ImGui.NET, OpenTK");
            ImGui.Dummy(new Vector2(0, Widgets.S(6)));
            Widgets.TextWrappedDim("No game data is included. Point the app at your own romfs dump.");
            ImGui.Dummy(new Vector2(0, Widgets.S(6)));
            if (ImGui.Button("Close", new Vector2(-1, 0)))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    private void HandleShortcuts()
    {
        var io = ImGui.GetIO();
        if (io.WantTextInput)
            return;
        if (io.KeyAlt && ImGui.IsKeyPressed((int)OpenTK.Input.Key.Left)) _state.GoBack();
        if (io.KeyAlt && ImGui.IsKeyPressed((int)OpenTK.Input.Key.Right)) _state.GoForward();
        if (ImGui.IsKeyPressed((int)OpenTK.Input.Key.F5) && _state.Status != LoadStatus.Loading && _state.Config.RomFsPath != null)
            _state.BeginLoad(_state.Config.RomFsPath);
        if (ImGui.IsKeyPressed((int)OpenTK.Input.Key.Escape) && !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId))
            _state.Select(null);
    }

    private void ApplyStartupOptions()
    {
        if (_startupApplied || _state.Status != LoadStatus.Loaded || _state.Catalog == null)
            return;
        _startupApplied = true;

        if (_options.BrowserTab is { } tab && Enum.TryParse<BrowserPanel.Tab>(tab, true, out var t))
            _browser.SetTab(t);
        if (_options.Search is { } search)
            _browser.Search = search;
        if (_options.Select is { } selector)
        {
            var item = ItemInfo.Resolve(_state.Catalog, selector);
            if (item != null)
                _state.Select(item, reveal: _options.BrowserTab == null);
            else
                Console.Error.WriteLine($"--select: nothing named '{selector}'");
        }
        if (_options.WorkspaceTab is { } wsTab)
            _workspace.ShowTab(wsTab);
        if (_options.Frame is { } frame)
            _pendingFrame = _pendingActorFrame = frame;
        _pendingAction = _options.Action;
        _pendingFire = _options.Fire;
        if (_options.Lighting is { } lighting)
            _workspace.Actor.SetLighting(lighting);
        if (_options.NoGrid)
            _workspace.Actor.RenderOptions.Grid = false;
        _pendingSolo = _options.Solo;
        if (_options.GameShaders is { } game)
            _workspace.Preview.RenderOptions.UseGameShaders = game;
    }

    public void Dispose()
    {
        _ctx.Textures.Dispose();
        _ctx.PrimitivePreview.Dispose();
        _ctx.ParticleRenderer.Dispose();
        _ctx.DisposeModels();
    }
}
