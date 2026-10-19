using System.Numerics;
using OdysseyParticleStudio.Rendering;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Smo.Actors;
using OdysseyParticleStudio.Smo.Graphics;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.UI;

/// <summary>A viewport as last drawn: its rectangle in window pixels (top-left origin) and its camera, for <c>--capture-info</c>.</summary>
public sealed record ViewportCapture(string Panel, Vector2 Min, Vector2 Size, ParticleCamera Camera, string? Action, float Time);

/// <summary>Services shared by all panels.</summary>
public sealed class UiContext(AppState state, TextureCache textures, PrimitivePreview primitivePreview, ParticleRenderer particleRenderer)
{
    /// <summary>The viewport drawn most recently (set by panels that draw one).</summary>
    public ViewportCapture? LastViewport { get; set; }

    public ParticleRenderer ParticleRenderer { get; } = particleRenderer;

    public AppState State { get; } = state;
    public TextureCache Textures { get; } = textures;
    public PrimitivePreview PrimitivePreview { get; } = primitivePreview;
    public EffectCatalog Catalog => State.Catalog ?? throw new InvalidOperationException("No catalog loaded.");

    private readonly List<Task> _background = [];
    private readonly Dictionary<string, Task<Actor>> _actors = new(StringComparer.Ordinal);
    private ModelRenderer? _models;
    private MaterialRenderer? _materials;
    private Task<MaterialShaderArchive>? _materialShaders;
    private Task<MaterialShaderArchive>? _skyShaders;
    private GraphicsLibrary? _graphics;
    private AglShaderLibrary? _aglShaders;
    private MaterialLightMaps? _lightMaps;
    private GameLighting? _lighting;
    private DeferredShading? _deferred;
    private HdrComposePass? _hdrCompose;
    private SkyCubeCapture? _skyCubes;

    /// <summary>Why the game's graphics settings couldn't be read, or null.</summary>
    public string? GraphicsError { get; private set; }

    /// <summary>The game's area presets, light maps and stage graphics areas (null if SystemData can't be read).</summary>
    public GraphicsLibrary? Graphics
    {
        get
        {
            if (_graphics == null && GraphicsError == null)
            {
                try { _graphics = GraphicsLibrary.Load(Catalog.RomFs); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { GraphicsError = ex.Message; }
            }
            return _graphics;
        }
    }

    /// <summary>SMO's agl shader programs compiled from the romfs sources (created on first use, on the GL thread).</summary>
    public AglShaderLibrary AglShaders => _aglShaders ??= new AglShaderLibrary(Catalog.RomFs);

    /// <summary>Stage cube maps captured from area skies.</summary>
    public SkyCubeCapture SkyCubes => _skyCubes ??= new SkyCubeCapture(AglShaders);

    /// <summary>The game's HDR compose (exposure and tone curve of an area preset).</summary>
    public HdrComposePass HdrCompose => _hdrCompose ??= new HdrComposePass(AglShaders);

    /// <summary>The game's deferred lighting pass (alDeferredShading) for model G-buffers.</summary>
    public DeferredShading Deferred => _deferred ??= new DeferredShading(AglShaders);

    /// <summary>The area lighting model materials use (null without the game's graphics settings).</summary>
    public GameLighting? Lighting => Graphics is { } graphics ? _lighting ??= new GameLighting(graphics, _lightMaps ??= new MaterialLightMaps(AglShaders)) : null;

    /// <summary>Draws actor models with simple lighting (created on first use, on the GL thread).</summary>
    public ModelRenderer Models => _models ??= new ModelRenderer();

    /// <summary>Draws actor models with SMO's own material shaders (created on first use, on the GL thread).</summary>
    public MaterialRenderer Materials => _materials ??= new MaterialRenderer(ParticleRenderer.GameShaders, ParticleRenderer.Environment);

    /// <summary>SMO's material shader archive (ShaderData/alRenderMaterial.szs, ≈90 MB), loaded in the background on first use.</summary>
    public Task<MaterialShaderArchive> MaterialShaders
    {
        get
        {
            if (_materialShaders == null)
            {
                var romFs = Catalog.RomFs;
                _materialShaders = Task.Run(() => MaterialShaderArchive.Load(romFs));
                Track(_materialShaders);
            }
            return _materialShaders;
        }
    }

    /// <summary>SMO's sky shaders (ShaderData/alRenderSky.szs), loaded in the background on first use.</summary>
    public Task<MaterialShaderArchive> SkyShaders
    {
        get
        {
            if (_skyShaders == null)
            {
                var romFs = Catalog.RomFs;
                _skyShaders = Task.Run(() => MaterialShaderArchive.Load(romFs, "alRenderSky"));
                Track(_skyShaders);
            }
            return _skyShaders;
        }
    }

    /// <summary>Loads an actor from ObjectData in the background (cached per archive name).</summary>
    public Task<Actor> LoadActor(string archiveName)
    {
        if (!_actors.TryGetValue(archiveName, out var task))
        {
            var catalog = Catalog;
            task = Task.Run(() => ActorLoader.Load(catalog.RomFs, catalog.Database, archiveName));
            _actors[archiveName] = task;
            Track(task);
        }
        return task;
    }

    /// <summary>Forgets loaded actors and their GPU data (e.g. after the romfs is reloaded).</summary>
    public void ClearActors()
    {
        foreach (var task in _actors.Values.Where(t => t.IsCompletedSuccessfully))
        {
            var actor = task.Result;
            _models?.Release(actor.Body.Model);
            _materials?.Release(actor.Body.Model);
            foreach (var part in actor.Parts)
            {
                _models?.Release(part.Model.Model);
                _materials?.Release(part.Model.Model);
            }
        }
        _actors.Clear();
        _materialShaders = null;
        _skyShaders = null;
        DisposeLighting();
        _graphics = null;
        GraphicsError = null;
    }

    private void DisposeLighting()
    {
        _lighting?.Dispose();
        _lightMaps?.Dispose();
        _deferred?.Dispose();
        _hdrCompose?.Dispose();
        _skyCubes?.Dispose();
        _aglShaders?.Dispose();
        (_lighting, _lightMaps, _deferred, _hdrCompose, _aglShaders, _skyCubes) = (null, null, null, null, null, null);
    }

    public void DisposeModels()
    {
        _models?.Dispose();
        _materials?.Dispose();
        DisposeLighting();
    }

    public void Select(object? item, bool reveal = true) => State.Select(item, reveal);

    /// <summary>Registers UI-initiated background work (e.g. shader translation) so scripted captures wait for it.</summary>
    public void Track(Task task) => _background.Add(task);

    public bool HasPendingWork
    {
        get
        {
            _background.RemoveAll(t => t.IsCompleted);
            return _background.Count > 0;
        }
    }
}

/// <summary>Display helpers for the selectable item types.</summary>
public static class ItemInfo
{
    public static string Label(object item) => item switch
    {
        EmitterSetNode s => s.Name,
        EmitterNode e => e.Name,
        TextureEntry t => t.Name,
        PrimitiveEntry p => p.Name,
        ActorEffectTable a => a.ActorName,
        ActorEffect fx => $"{fx.Owner.ActorName} › {fx.Name}",
        _ => item.ToString() ?? "",
    };

    public static string Kind(object item) => item switch
    {
        EmitterSetNode => "Emitter set",
        EmitterNode e => e.IsChild ? "Child emitter" : "Emitter",
        TextureEntry => "Texture",
        PrimitiveEntry => "Primitive",
        ActorEffectTable => "Actor",
        ActorEffect => "Actor effect",
        _ => "",
    };

    public static string Icon(object item) => item switch
    {
        EmitterSetNode => Icons.Layers,
        EmitterNode => Icons.Color,
        TextureEntry => Icons.Photo,
        PrimitiveEntry => Icons.Globe,
        ActorEffectTable => Icons.Contact,
        ActorEffect => Icons.Play,
        _ => "",
    };

    public static Vector4 Accent(object item) => item switch
    {
        EmitterSetNode => Theme.Accent,
        EmitterNode e => e.IsChild ? Theme.Violet : Theme.Teal,
        TextureEntry => Theme.Gold,
        PrimitiveEntry => Theme.Blue,
        ActorEffectTable => Theme.Green,
        ActorEffect => Theme.Green,
        _ => Theme.Text,
    };

    public static string SourceLabel(PtclResource resource) => resource.Source == PtclSource.Patch ? "PATCH" : "BASE";

    public static Vector4 SourceColor(PtclResource resource) => resource.Source == PtclSource.Patch ? Theme.Gold : Theme.TextDim;

    /// <summary>
    /// Resolves a command-line selector: "set:Name", "emitter:Set/Emitter", "texture:Name", "primitive:Name",
    /// "actor:Name", "effect:Actor/Effect", or a bare name tried in that order.
    /// </summary>
    public static object? Resolve(EffectCatalog catalog, string selector)
    {
        string kind = "", name = selector;
        int colon = selector.IndexOf(':');
        if (colon > 0)
            (kind, name) = (selector[..colon].ToLowerInvariant(), selector[(colon + 1)..]);

        object? Set() => catalog.FindEmitterSets(name).FirstOrDefault();
        object? Emitter()
        {
            int slash = name.IndexOf('/');
            if (slash < 0) return null;
            var set = catalog.FindEmitterSets(name[..slash]).FirstOrDefault();
            return set?.AllEmitters.FirstOrDefault(e => e.Path == name);
        }
        object? Texture() => catalog.Resources.SelectMany(r => r.Textures).FirstOrDefault(t => t.Name == name);
        object? Primitive() => catalog.Resources.SelectMany(r => r.Primitives).FirstOrDefault(p => p.Name == name);
        object? Actor() => catalog.Database.Actors.FirstOrDefault(a => a.ActorName == name);
        object? Effect()
        {
            int slash = name.IndexOf('/');
            if (slash < 0) return null;
            return catalog.Database.Actors.FirstOrDefault(a => a.ActorName == name[..slash])?.Effects.FirstOrDefault(e => e.Name == name[(slash + 1)..]);
        }

        return kind switch
        {
            "set" => Set(),
            "emitter" => Emitter(),
            "texture" => Texture(),
            "primitive" => Primitive(),
            "actor" => Actor(),
            "effect" => Effect(),
            _ => Set() ?? Emitter() ?? Texture() ?? Primitive() ?? Actor() ?? Effect(),
        };
    }
}
