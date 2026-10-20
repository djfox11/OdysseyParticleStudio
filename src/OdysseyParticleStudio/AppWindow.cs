using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using CafeStudio.UI;
using ImGuiNET;
using OdysseyParticleStudio.Rendering;
using OdysseyParticleStudio.UI;
using OpenTK;
using OpenTK.Graphics;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio;

/// <summary>Command-line options, mainly for scripted screenshots.</summary>
public sealed class StartupOptions
{
    public string? RomFs { get; set; }
    public string? CapturePath { get; set; }

    /// <summary>JSON written with the capture: the last viewport's rectangle and camera (for comparisons with other renderers).</summary>
    public string? CaptureInfoPath { get; set; }
    public string? Select { get; set; }
    public string? WorkspaceTab { get; set; }
    public string? BrowserTab { get; set; }
    public string? Search { get; set; }
    public float? Frame { get; set; }
    public int? ShaderCheck { get; set; }
    public bool? GameShaders { get; set; }
    public string? Solo { get; set; }
    public string? Action { get; set; }
    public string? Fire { get; set; }
    public string? Lighting { get; set; }

    /// <summary>Hides the actor view's floor grid (cleaner captures for comparing backgrounds).</summary>
    public bool NoGrid { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }

    public static StartupOptions Parse(string[] args)
    {
        var o = new StartupOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--romfs": o.RomFs = Next(); break;
                case "--capture": o.CapturePath = Next(); break;
                case "--capture-info": o.CaptureInfoPath = Next(); break;
                case "--select": o.Select = Next(); break;
                case "--tab": o.WorkspaceTab = Next(); break;
                case "--browser-tab": o.BrowserTab = Next(); break;
                case "--search": o.Search = Next(); break;
                case "--shader-check": o.ShaderCheck = int.TryParse(Next(), out var n) ? n : 200; break;
                case "--frame": o.Frame = float.TryParse(Next(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : null; break;
                case "--solo": o.Solo = Next(); break;
                case "--action": o.Action = Next(); break;
                case "--fire": o.Fire = Next(); break;
                case "--lighting": o.Lighting = Next(); break;
                case "--no-grid": o.NoGrid = true; break;
                case "--renderer": o.GameShaders = Next() switch { "game" => true, "generic" => false, _ => null }; break;
                case "--size":
                    var parts = (Next() ?? "").Split('x');
                    if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
                        (o.Width, o.Height) = (w, h);
                    break;
                default:
                    if (o.RomFs == null && !args[i].StartsWith("--"))
                        o.RomFs = args[i];
                    break;
            }
        }
        if (o.RomFs != null)
            o.RomFs = Path.GetFullPath(o.RomFs);
        if (o.CapturePath != null)
            o.CapturePath = Path.GetFullPath(o.CapturePath);
        return o;
    }
}

public sealed class AppWindow : GameWindow
{
    private readonly AppState _state;
    private readonly StartupOptions _options;
    private ImGuiController _imgui = null!;
    private MainLayout _layout = null!;
    private float _appliedScale;
    private int _framesSinceReady;

    public AppWindow(AppState state, StartupOptions options)
        : base(options.Width ?? state.Config.WindowWidth, options.Height ?? state.Config.WindowHeight,
               new GraphicsMode(new ColorFormat(32), 24, 8, 4), "Odyssey Particle Studio",
               GameWindowFlags.Default, DisplayDevice.Default, 4, 5, GraphicsContextFlags.Default)
    {
        _state = state;
        _options = options;
        VSync = VSyncMode.On;
    }

    /// <summary>DPI scale of the monitor the window is on, times the user's UI scale.</summary>
    private float TargetScale
    {
        get
        {
            float dpi = 96;
            try { dpi = GetDpiForWindow(WindowInfo.Handle); } catch (EntryPointNotFoundException) { }
            return MathF.Round(Math.Clamp(dpi / 96f * _state.Config.UiScale, 0.75f, 4f) * 8) / 8;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        _imgui = new ImGuiController(Width, Height);
        unsafe { ImGui.GetIO().NativePtr->IniFilename = null; } // static layout, nothing to persist
        ImGui.GetIO().ConfigWindowsMoveFromTitleBarOnly = true;
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;

        // The controller begins a frame in its constructor, which locks the font atlas; end it so fonts can be rebuilt.
        ImGui.EndFrame();
        ApplyScale(TargetScale);

        _layout = new MainLayout(_state, _options, this);
        _state.BeginLoad(_options.RomFs ?? _state.Config.RomFsPath);
    }

    private void ApplyScale(float scale)
    {
        _appliedScale = scale;
        Widgets.Scale = scale;
        Fonts.Build(scale);
        _imgui.RecreateFontDeviceTexture();
        Theme.Apply(scale);
    }

    /// <summary>
    /// A second GL context sharing objects with the window's, for background work on another thread (make it current
    /// there with <see cref="NativeWindow.WindowInfo"/>). The window's context stays current on this thread.
    /// </summary>
    public IGraphicsContext CreateSharedContext()
    {
        var context = new GraphicsContext(new GraphicsMode(new ColorFormat(32), 24, 8, 4), WindowInfo, 4, 5, GraphicsContextFlags.Default);
        context.MakeCurrent(null);
        MakeCurrent();
        return context;
    }

    protected override void OnRenderFrame(FrameEventArgs e)
    {
        base.OnRenderFrame(e);
        MainThread.RunPending(TimeSpan.FromMilliseconds(12));

        // Between frames the atlas is unlocked, so a scale change (UI scale setting or monitor DPI) can rebuild fonts here.
        float target = TargetScale;
        if (MathF.Abs(target - _appliedScale) > 0.01f)
            ApplyScale(target);

        if (_options.ShaderCheck is { } count && _state.Status == LoadStatus.Loaded && _state.Catalog != null)
        {
            Rendering.ShaderCheck.Run(_state.Catalog, count);
            Rendering.ShaderCheck.RunMaterials(_state.Catalog);
            Exit();
            return;
        }

        _imgui.Update(this, (float)e.Time);

        GL.Viewport(0, 0, Width, Height);
        var bg = Theme.Background;
        GL.ClearColor(bg.X, bg.Y, bg.Z, 1);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        _layout.Draw(Width, Height);

        // Offscreen previews change the viewport; restore it for ImGui.
        GL.Viewport(0, 0, Width, Height);
        _imgui.Render();

        if (_options.CapturePath != null && _layout.IsIdle)
        {
            // Give layout, lazy loads and fonts a few frames to settle before capturing.
            if (++_framesSinceReady == 20)
            {
                Capture(_options.CapturePath);
                Exit();
            }
        }
        else if (_state.Status == LoadStatus.Failed && _options.CapturePath != null && ++_framesSinceReady == 20)
        {
            Capture(_options.CapturePath);
            Exit();
        }

        SwapBuffers();
    }

    private void Capture(string path)
    {
        foreach (var line in _layout.DescribeRenderStatus())
            Console.Error.WriteLine(line);
        var pixels = new byte[Width * Height * 4];
        GL.ReadBuffer(ReadBufferMode.Back);
        GL.ReadPixels(0, 0, Width, Height, OpenTK.Graphics.OpenGL.PixelFormat.Bgra, PixelType.UnsignedByte, pixels);
        using var bitmap = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        for (int y = 0; y < Height; y++)
        {
            // GL rows start at the bottom; force alpha opaque.
            int src = (Height - 1 - y) * Width * 4;
            for (int x = 3; x < Width * 4; x += 4)
                pixels[src + x] = 255;
            Marshal.Copy(pixels, src, data.Scan0 + y * data.Stride, Width * 4);
        }
        bitmap.UnlockBits(data);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bitmap.Save(path, ImageFormat.Png);
        Console.WriteLine($"Captured {path}");
        if (_options.CaptureInfoPath != null)
            WriteCaptureInfo(Path.GetFullPath(_options.CaptureInfoPath));
    }

    /// <summary>The last viewport's rectangle (window pixels, top-left origin) and camera, as JSON. Matrices are row-major (System.Numerics, row vectors).</summary>
    private void WriteCaptureInfo(string path)
    {
        if (_layout.LastViewport is not { } viewport)
        {
            Console.Error.WriteLine("--capture-info: no viewport was drawn");
            return;
        }
        static float[] Matrix(System.Numerics.Matrix4x4 m) =>
            [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
        static float[] Vector(System.Numerics.Vector3 v) => [v.X, v.Y, v.Z];
        var camera = viewport.Camera;
        var info = new
        {
            window = new[] { Width, Height },
            viewport = new { panel = viewport.Panel, min = new[] { viewport.Min.X, viewport.Min.Y }, size = new[] { viewport.Size.X, viewport.Size.Y } },
            camera = new
            {
                view = Matrix(camera.View),
                projection = Matrix(camera.Projection),
                position = Vector(camera.Position),
                right = Vector(camera.Right),
                up = Vector(camera.Up),
                forward = Vector(camera.Forward),
                near = camera.Near,
                far = camera.Far,
            },
            action = viewport.Action,
            time = viewport.Time,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(info, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Capture info {path}");
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        GL.Viewport(0, 0, Width, Height);
        _imgui?.WindowResized(Width, Height);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        _imgui.PressChar(e.KeyChar);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (WindowState == WindowState.Normal && _options.Width == null)
        {
            _state.Config.WindowWidth = Width;
            _state.Config.WindowHeight = Height;
        }
        _state.Config.Save();
        _layout?.Dispose();
        base.OnClosing(e);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
