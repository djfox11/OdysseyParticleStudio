using OdysseyParticleStudio.Formats;
using System.Diagnostics;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.Smo;

/// <summary>An actor effect resource reference, resolved (or not) to an emitter set.</summary>
public sealed record EffectUsage(ActorEffect Effect, EffectResourceRef Reference);

/// <summary>
/// Everything the viewer needs from the game: the base and patch ptcl files, EffectDataBase, and
/// cross-reference indices (which actors use a set, which emitters use a texture, primitive or shader).
/// </summary>
public sealed class EffectCatalog
{
    private readonly Dictionary<string, List<EffectUsage>> _usagesBySetName = new(StringComparer.Ordinal);
    private readonly Dictionary<TextureEntry, List<EmitterNode>> _textureUsers = new();
    private readonly Dictionary<PrimitiveEntry, List<EmitterNode>> _primitiveUsers = new();
    private readonly Dictionary<(PtclResource, int), List<EmitterNode>> _shaderUsers = new();

    public GameRomFs RomFs { get; }
    public PtclResource Base { get; }
    public PtclResource? Patch { get; }
    public EffectDatabase Database { get; }
    public IReadOnlyList<PtclResource> Resources { get; }
    public TimeSpan LoadTime { get; private set; }

    /// <summary>Emitter set names defined in both the base and the patch file.</summary>
    public IReadOnlyList<string> SetsInBothFiles { get; }

    /// <summary>Resource names referenced from EffectDataBase that no ptcl file defines.</summary>
    public IReadOnlyList<EffectUsage> UnresolvedReferences { get; }

    private EffectCatalog(GameRomFs romFs, PtclResource @base, PtclResource? patch, EffectDatabase database)
    {
        RomFs = romFs;
        Base = @base;
        Patch = patch;
        Database = database;
        Resources = patch != null ? [@base, patch] : [@base];

        SetsInBothFiles = patch == null
            ? []
            : @base.EmitterSets.Select(s => s.Name).Intersect(patch.EmitterSets.Select(s => s.Name), StringComparer.Ordinal).ToList();

        var unresolved = new List<EffectUsage>();
        foreach (var effect in database.Actors.SelectMany(a => a.Effects))
        {
            foreach (var reference in effect.Resources)
            {
                var usage = new EffectUsage(effect, reference);
                if (FindEmitterSets(reference.ResourceName).Count == 0)
                    unresolved.Add(usage);
                if (!_usagesBySetName.TryGetValue(reference.ResourceName, out var list))
                    _usagesBySetName[reference.ResourceName] = list = [];
                list.Add(usage);
            }
        }
        UnresolvedReferences = unresolved;

        foreach (var resource in Resources)
        {
            foreach (var emitter in resource.EmitterSets.SelectMany(s => s.AllEmitters))
            {
                foreach (var (_, _, texture) in emitter.UsedSamplers())
                    if (texture != null)
                        Add(_textureUsers, texture, emitter);
                if (emitter.ParticlePrimitive is { } p)
                    Add(_primitiveUsers, p, emitter);
                if (emitter.VolumePrimitive is { } v && v != emitter.ParticlePrimitive)
                    Add(_primitiveUsers, v, emitter);
                Add(_shaderUsers, (resource, emitter.Data.ShaderReferences.ShaderIndex), emitter);
            }
        }
    }

    public static EffectCatalog Load(GameRomFs romFs, IProgress<string>? progress = null)
    {
        var sw = Stopwatch.StartNew();

        progress?.Report("Decompressing EffectPtcl.szs…");
        var baseResource = LoadPtcl(romFs.EffectPtclPath, PtclSource.Base, "EffectPtcl", progress);

        PtclResource? patch = null;
        if (File.Exists(romFs.EffectPtclPatchPath))
            patch = LoadPtcl(romFs.EffectPtclPatchPath, PtclSource.Patch, "EffectPtclPatch", progress);

        progress?.Report("Reading EffectDataBase…");
        var database = File.Exists(romFs.EffectDataBasePath)
            ? EffectDatabase.Load(romFs.EffectDataBasePath)
            : EffectDatabase.Empty;

        progress?.Report("Indexing…");
        var catalog = new EffectCatalog(romFs, baseResource, patch, database);
        catalog.LoadTime = sw.Elapsed;
        return catalog;
    }

    private static PtclResource LoadPtcl(string szsPath, PtclSource source, string label, IProgress<string>? progress)
    {
        var archive = SarcArchive.Open(szsPath);
        var entry = archive.Entries.FirstOrDefault(e => e.Name.EndsWith(".ptcl", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"{Path.GetFileName(szsPath)} contains no .ptcl file.");
        progress?.Report($"Parsing {label} ({entry.Data.Length / (1024 * 1024)} MB)…");
        return PtclResource.Load(entry.Data.ToArray(), source, label);
    }

    /// <summary>All emitter sets with this name, patch file first.</summary>
    public IReadOnlyList<EmitterSetNode> FindEmitterSets(string name)
    {
        var result = new List<EmitterSetNode>(2);
        if (Patch?.FindEmitterSet(name) is { } p)
            result.Add(p);
        if (Base.FindEmitterSet(name) is { } b)
            result.Add(b);
        return result;
    }

    public IReadOnlyList<EffectUsage> GetUsages(string setName) =>
        _usagesBySetName.TryGetValue(setName, out var list) ? list : [];

    public IReadOnlyList<EmitterNode> GetTextureUsers(TextureEntry texture) =>
        _textureUsers.TryGetValue(texture, out var list) ? list : [];

    public IReadOnlyList<EmitterNode> GetPrimitiveUsers(PrimitiveEntry primitive) =>
        _primitiveUsers.TryGetValue(primitive, out var list) ? list : [];

    public IReadOnlyList<EmitterNode> GetShaderUsers(PtclResource resource, int variation) =>
        _shaderUsers.TryGetValue((resource, variation), out var list) ? list : [];

    private static void Add<TKey>(Dictionary<TKey, List<EmitterNode>> map, TKey key, EmitterNode emitter) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        list.Add(emitter);
    }
}
