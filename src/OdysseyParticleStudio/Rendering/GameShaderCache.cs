using System.Diagnostics;
using System.Threading;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Smo.Actors;
using OdysseyParticleStudio.Vfx;
using OdysseyParticleStudio.Vfx.Shaders;
using OpenTK.Graphics;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

public enum GameShaderState { Translating, Compiling, Ready, Failed }

/// <summary>A compiled game shader program with the attribute locations its vertex shader declares.</summary>
public sealed class GameShaderProgram : IDisposable
{
    public required int Handle { get; init; }
    public required IReadOnlyList<GameShaderInput> InputList { get; init; }
    public required int VertexConstantsBuffer { get; init; }
    public required int FragmentConstantsBuffer { get; init; }
    public required TimeSpan CompileTime { get; init; }

    /// <summary>Vertex input name → attribute location.</summary>
    public IReadOnlyDictionary<string, int> Inputs => _inputs ??= InputList.ToDictionary(i => i.Name, i => i.Location);
    private Dictionary<string, int>? _inputs;

    public void Dispose()
    {
        GL.DeleteProgram(Handle);
        GL.DeleteBuffer(VertexConstantsBuffer);
        GL.DeleteBuffer(FragmentConstantsBuffer);
    }
}

/// <summary>
/// The game's shader variations as GL programs.
/// <list type="bullet">
/// <item>Requested programs load from the on-disk binary cache (<see cref="ShaderBinaryCache"/>) without translating,
/// or are translated on a worker thread and compiled. With KHR_parallel_shader_compile the driver compiles on its
/// own threads and <see cref="Pump"/> only polls, so the render thread doesn't wait for compiles.</item>
/// <item><see cref="StartWarmup"/> fills the disk cache with every variation the catalog uses, translating and
/// compiling on a background thread with its own shared GL context, so it never touches the render thread.</item>
/// </list>
/// </summary>
public sealed class GameShaderCache : IDisposable
{
    /// <param name="getVariation">The BNSH variation (its bytecode keys the disk cache).</param>
    /// <param name="createSource">Translates and prepares the program (worker thread).</param>
    /// <param name="salt">Separates kinds of program in the disk cache (the same bytecode is prepared differently per kind).</param>
    private sealed class Entry(Func<ShaderLibrary.BnshFile.ShaderVariation?> getVariation, Func<IShaderProgramSource> createSource, string salt)
    {
        public readonly Func<ShaderLibrary.BnshFile.ShaderVariation?> GetVariation = getVariation;
        public readonly Func<IShaderProgramSource> CreateSource = createSource;
        public readonly string Salt = salt;
        public GameShaderState State = GameShaderState.Translating;
        public IShaderProgramSource? Source;
        public GameShaderProgram? Program;
        public string? Error;
        public string? Key;
        public CachedShader? Cached;
    }

    /// <summary>A program whose compile/link was started and not yet collected.</summary>
    private sealed class Compilation
    {
        public required int Program, Vertex, Fragment;
        public required IShaderProgramSource Source;
        public required string? Key;
        public required Entry? Entry;
        public required Stopwatch Timer;
    }

    /// <summary>Uniform blocks in the translated code are declared as 4096 vec4s; bound ranges must cover that.</summary>
    public const int BlockSize = 4096 * 16;

    /// <summary>Requested compiles started per frame when the driver compiles in parallel.</summary>
    private const int MaxStartsPerFrame = 8;

    private readonly Dictionary<(object Owner, int Index), Entry> _entries = new();
    private readonly Queue<Entry> _toStart = new();
    private readonly List<Compilation> _inFlight = [];
    private readonly ShaderBinaryCache? _disk;
    private readonly List<Task> _writes = [];
    private readonly bool _parallel;
    private int _translatingOnDemand;
    private CancellationTokenSource? _warmupCancel;
    private Thread? _warmupThread;
    private int _warmupTotal, _warmupDone;

    /// <summary>Call on the GL thread with the main context current.</summary>
    public GameShaderCache()
    {
        var extensions = new HashSet<string>();
        GL.GetInteger(GetPName.NumExtensions, out int count);
        for (int i = 0; i < count; i++)
            extensions.Add(GL.GetString(StringNameIndexed.Extensions, i));

        if (extensions.Contains("GL_KHR_parallel_shader_compile"))
        {
            GL.Khr.MaxShaderCompilerThreads(0xFFFFFFFFu);
            _parallel = true;
        }
        else if (extensions.Contains("GL_ARB_parallel_shader_compile"))
        {
            GL.Arb.MaxShaderCompilerThreads(0xFFFFFFFFu);
            _parallel = true;
        }

        GL.GetInteger(GetPName.NumProgramBinaryFormats, out int formats);
        if (formats > 0)
            _disk = new ShaderBinaryCache($"{GL.GetString(StringName.Vendor)}|{GL.GetString(StringName.Renderer)}|{GL.GetString(StringName.Version)}");
    }

    /// <summary>Requested programs not ready yet (warm-up work is not counted).</summary>
    public int PendingCount => _entries.Values.Count(e => e.State is GameShaderState.Translating or GameShaderState.Compiling);

    /// <summary>Whether compiled programs can be saved (the driver supports program binaries).</summary>
    public bool CanCacheToDisk => _disk != null;

    /// <summary>Background warm-up progress: variations checked or compiled, out of all variations in use. Total is 0 when idle.</summary>
    public (int Done, int Total) WarmupProgress => (Volatile.Read(ref _warmupDone), Volatile.Read(ref _warmupTotal));

    /// <summary>Returns the program if ready; otherwise starts preparing it. <paramref name="error"/> explains failures.</summary>
    public GameShaderProgram? Get(PtclResource resource, int variation, out GameShaderState state, out string? error) =>
        Get((resource, variation), () => resource.GetShaderVariation(variation),
            () => GameShaderSource.Create(ShaderTranslator.TranslateCached(resource, variation)), "", out state, out error);

    /// <summary>A model material program (alRenderMaterial), prepared like particle programs and cached the same way.</summary>
    public GameShaderProgram? GetMaterial(MaterialProgram program, out GameShaderState state, out string? error) =>
        Get((program.Model, program.Index), () => program.Model.GetVariation(program.Index),
            () => MaterialShaderSource.Create(ShaderTranslator.Translate(program.Model.GetVariation(program.Index), program.Index, compute: false)),
            "material", out state, out error);

    private GameShaderProgram? Get((object, int) key, Func<ShaderLibrary.BnshFile.ShaderVariation?> variation, Func<IShaderProgramSource> createSource,
        string salt, out GameShaderState state, out string? error)
    {
        if (!_entries.TryGetValue(key, out var entry))
        {
            entry = new Entry(variation, createSource, salt);
            _entries[key] = entry;
            Prepare(entry, useDisk: _disk != null);
        }
        state = entry.State;
        error = entry.Error;
        return entry.Program;
    }

    /// <summary>
    /// On a worker thread: reads the cached binary (no translation needed), or translates the variation. Either way
    /// the entry is then queued for <see cref="Pump"/>.
    /// </summary>
    private void Prepare(Entry entry, bool useDisk)
    {
        entry.State = GameShaderState.Translating;
        Interlocked.Increment(ref _translatingOnDemand);
        Task.Run(() =>
        {
            try
            {
                string? key = _disk != null ? ShaderBinaryCache.KeyOf(entry.GetVariation(), entry.Salt) : null;
                var cached = useDisk && key != null ? _disk!.TryRead(key) : null;
                var source = cached == null ? entry.CreateSource() : null;
                MainThread.Post(() =>
                {
                    entry.Key = key;
                    entry.Cached = cached;
                    entry.Source = source;
                    entry.State = GameShaderState.Compiling;
                    _toStart.Enqueue(entry);
                });
            }
            catch (Exception ex)
            {
                MainThread.Post(() =>
                {
                    entry.State = GameShaderState.Failed;
                    entry.Error = ex.Message;
                });
            }
            finally
            {
                Interlocked.Decrement(ref _translatingOnDemand);
            }
        });
    }

    /// <summary>
    /// Advances requested programs; call once per frame on the GL thread. Cached binaries load immediately, the rest
    /// start compiling, and finished compiles are collected (and saved to disk).
    /// </summary>
    public void Pump()
    {
        int started = 0;
        while (_toStart.Count > 0 && started < (_parallel ? MaxStartsPerFrame : 1))
        {
            var entry = _toStart.Dequeue();
            if (entry.Cached is { } cached)
            {
                entry.Cached = null;
                if (!TryLoadBinary(entry, cached))
                    Prepare(entry, useDisk: false); // rejected by the driver: translate and compile instead
                continue;
            }
            _inFlight.Add(Start(entry.Source!, entry.Key, entry));
            started++;
        }

        for (int i = _inFlight.Count - 1; i >= 0; i--)
        {
            var compilation = _inFlight[i];
            if (_parallel)
            {
                GL.GetProgram(compilation.Program, (GetProgramParameterName)All.CompletionStatusKhr, out int done);
                if (done == 0)
                    continue;
            }
            _inFlight.RemoveAt(i);
            Finish(compilation);
        }
    }

    /// <summary>
    /// Fills the disk cache with every shader variation the catalog's emitters use, on a background thread with its
    /// own GL context (<paramref name="createContext"/> is called here, on the GL thread; it must return a context
    /// sharing objects with the main one and leave the main context current). Variations already cached are skipped
    /// without translating. Restarting (e.g. after a reload) cancels the previous run.
    /// </summary>
    public void StartWarmup(EffectCatalog catalog, Func<IGraphicsContext> createContext, OpenTK.Platform.IWindowInfo window)
    {
        StopWarmup();
        if (_disk == null)
            return;

        var variations = catalog.Resources
            .SelectMany(r => r.EmitterSets.SelectMany(s => s.AllEmitters).Select(e => (Resource: r, Index: e.Data.ShaderReferences.ShaderIndex)))
            .Distinct()
            .ToList();

        IGraphicsContext context;
        try
        {
            context = createContext();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Shader warm-up disabled: could not create a background GL context ({ex.Message})");
            return;
        }

        var cancel = _warmupCancel = new CancellationTokenSource();
        _warmupTotal = variations.Count;
        _warmupDone = 0;
        var disk = _disk;
        _warmupThread = new Thread(() =>
        {
            context.MakeCurrent(window);
            try
            {
                foreach (var (resource, index) in variations)
                {
                    if (cancel.IsCancellationRequested)
                        break;
                    var variation = resource.GetShaderVariation(index);
                    string? key = ShaderBinaryCache.KeyOf(variation);
                    if (key != null && !disk.Contains(key))
                    {
                        // Requested shaders share the translator lock; let them go first.
                        while (Volatile.Read(ref _translatingOnDemand) > 0 && !cancel.IsCancellationRequested)
                            Thread.Sleep(5);
                        WarmOne(disk, key, variation!, index);
                    }
                    Interlocked.Increment(ref _warmupDone);
                }
            }
            finally
            {
                context.MakeCurrent(null);
                context.Dispose();
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "Shader cache warm-up",
        };
        _warmupThread.Start();
    }

    /// <summary>Translates and compiles one variation on the warm-up thread, and saves its binary.</summary>
    private static void WarmOne(ShaderBinaryCache disk, string key, ShaderLibrary.BnshFile.ShaderVariation variation, int index)
    {
        GameShaderSource source;
        try
        {
            // Uncached translation: keeping every variation's GLSL in memory would cost gigabytes.
            source = GameShaderSource.Create(ShaderTranslator.Translate(variation, index, compute: false));
        }
        catch (Exception)
        {
            return; // reported when the variation is requested
        }
        var c = Start(source, key, null);
        bool ok = LinkError(c) == null;
        DeleteShaders(c);
        if (ok && ReadBinary(c.Program, source) is { } shader)
            disk.Write(key, shader);
        GL.DeleteProgram(c.Program);
    }

    /// <summary>Cancels the background warm-up and waits for it to stop (at most one compile).</summary>
    public void StopWarmup()
    {
        _warmupCancel?.Cancel();
        _warmupThread?.Join(TimeSpan.FromSeconds(10));
        _warmupCancel = null;
        _warmupThread = null;
        _warmupTotal = _warmupDone = 0;
    }

    private bool TryLoadBinary(Entry entry, CachedShader cached)
    {
        var timer = Stopwatch.StartNew();
        int program = GL.CreateProgram();
        GL.ProgramBinary(program, (BinaryFormat)cached.Format, cached.Binary, cached.Binary.Length);
        GL.GetProgram(program, GetProgramParameterName.LinkStatus, out int linked);
        if (linked == 0)
        {
            GL.DeleteProgram(program);
            if (entry.Key != null) _disk?.Remove(entry.Key);
            return false;
        }
        entry.Program = Wrap(program, cached.Inputs, cached.VertexConstants, cached.FragmentConstants, timer.Elapsed);
        entry.State = GameShaderState.Ready;
        return true;
    }

    /// <summary>Starts compiling and linking without waiting for the result.</summary>
    private static Compilation Start(IShaderProgramSource source, string? key, Entry? entry)
    {
        var timer = Stopwatch.StartNew();
        int vs = CreateStage(ShaderType.VertexShader, source.Vertex);
        int fs = CreateStage(ShaderType.FragmentShader, source.Fragment);
        int program = GL.CreateProgram();
        GL.ProgramParameter(program, ProgramParameterName.ProgramBinaryRetrievableHint, 1);
        GL.AttachShader(program, vs);
        GL.AttachShader(program, fs);
        GL.LinkProgram(program);
        return new Compilation { Program = program, Vertex = vs, Fragment = fs, Source = source, Key = key, Entry = entry, Timer = timer };
    }

    /// <summary>Collects a finished requested compile: wraps the program and saves its binary, or records the error.</summary>
    private void Finish(Compilation c)
    {
        var entry = c.Entry!;
        string? error = LinkError(c);
        DeleteShaders(c);
        if (error != null)
        {
            GL.DeleteProgram(c.Program);
            entry.State = GameShaderState.Failed;
            entry.Error = error;
            Console.Error.WriteLine($"Game shader failed to compile: {error}");
            return;
        }
        if (c.Key != null && _disk != null && ReadBinary(c.Program, c.Source) is { } shader)
        {
            var disk = _disk;
            string key = c.Key;
            _writes.RemoveAll(t => t.IsCompleted);
            _writes.Add(Task.Run(() => disk.Write(key, shader)));
        }
        entry.Program = Wrap(c.Program, c.Source.Inputs, c.Source.VertexConstants, c.Source.FragmentConstants, c.Timer.Elapsed);
        entry.Source = null;
        entry.State = GameShaderState.Ready;
    }

    private static CachedShader? ReadBinary(int program, IShaderProgramSource source)
    {
        GL.GetProgram(program, (GetProgramParameterName)All.ProgramBinaryLength, out int length);
        if (length <= 0)
            return null;
        var binary = new byte[length];
        GL.GetProgramBinary(program, length, out _, out BinaryFormat format, binary);
        return new CachedShader((int)format, binary, source.Inputs, source.VertexConstants, source.FragmentConstants);
    }

    /// <summary>Compiles synchronously on the GL thread (throws with the first compiler error). Bypasses the disk cache.</summary>
    public static GameShaderProgram Compile(IShaderProgramSource source)
    {
        var c = Start(source, null, null);
        string? error = LinkError(c);
        DeleteShaders(c);
        if (error != null)
        {
            GL.DeleteProgram(c.Program);
            throw new InvalidOperationException(error);
        }
        return Wrap(c.Program, source.Inputs, source.VertexConstants, source.FragmentConstants, c.Timer.Elapsed);
    }

    private static GameShaderProgram Wrap(int program, IReadOnlyList<GameShaderInput> inputs, byte[] vertexConstants, byte[] fragmentConstants, TimeSpan time) => new()
    {
        Handle = program,
        InputList = inputs,
        VertexConstantsBuffer = CreateConstantBuffer(vertexConstants),
        FragmentConstantsBuffer = CreateConstantBuffer(fragmentConstants),
        CompileTime = time,
    };

    /// <summary>The first compiler or linker error, or null if the program linked. Blocks until the compile is done.</summary>
    private static string? LinkError(Compilation c)
    {
        GL.GetProgram(c.Program, GetProgramParameterName.LinkStatus, out int linked);
        if (linked != 0)
            return null;
        foreach (var (shader, stage) in new[] { (c.Vertex, "Vertex"), (c.Fragment, "Fragment") })
        {
            GL.GetShader(shader, ShaderParameter.CompileStatus, out int ok);
            if (ok == 0)
                return $"{stage} compile failed: {FirstLine(GL.GetShaderInfoLog(shader))}";
        }
        return $"Link failed: {FirstLine(GL.GetProgramInfoLog(c.Program))}";
    }

    private static void DeleteShaders(Compilation c)
    {
        GL.DetachShader(c.Program, c.Vertex);
        GL.DetachShader(c.Program, c.Fragment);
        GL.DeleteShader(c.Vertex);
        GL.DeleteShader(c.Fragment);
    }

    private static int CreateConstantBuffer(byte[] constants)
    {
        var data = new byte[BlockSize];
        constants.AsSpan(0, Math.Min(constants.Length, data.Length)).CopyTo(data);
        int buffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.UniformBuffer, buffer);
        GL.BufferData(BufferTarget.UniformBuffer, data.Length, data, BufferUsageHint.StaticDraw);
        GL.BindBuffer(BufferTarget.UniformBuffer, 0);
        return buffer;
    }

    private static int CreateStage(ShaderType type, string source)
    {
        int shader = GL.CreateShader(type);
        GL.ShaderSource(shader, source);
        GL.CompileShader(shader);
        return shader;
    }

    private static string FirstLine(string log) =>
        log.Split('\n').FirstOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase))?.Trim() ?? log.Trim();

    public void Dispose()
    {
        StopWarmup();
        // Let binaries being written finish, so they aren't lost (or left as temp files) when the app exits.
        Task.WaitAll(_writes.ToArray(), TimeSpan.FromSeconds(5));
        foreach (var c in _inFlight)
        {
            DeleteShaders(c);
            GL.DeleteProgram(c.Program);
        }
        _inFlight.Clear();
        foreach (var entry in _entries.Values)
            entry.Program?.Dispose();
        _entries.Clear();
    }
}
