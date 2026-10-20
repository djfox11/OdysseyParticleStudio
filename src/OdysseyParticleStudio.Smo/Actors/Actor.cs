using System.Collections.Concurrent;
using System.Numerics;
using BfresLibrary;
using BfresLibrary.Switch;
using OdysseyParticleStudio.Formats;
using OdysseyParticleStudio.Models;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.Smo.Actors;

/// <summary>One archive's model plus the animations it can play (its own and those of its animation archive).</summary>
public sealed class ActorModel
{
    private readonly Dictionary<string, SkeletalAnim> _skeletal;
    private readonly Dictionary<string, VisibilityAnim> _visibility;
    private readonly ConcurrentDictionary<string, SkeletalAnimation> _skeletalCache = new();
    private readonly ConcurrentDictionary<string, VisibilityAnimation> _visibilityCache = new();

    internal ActorModel(string archiveName, ModelData model, IEnumerable<ResFile> animationSources, string materialCategory)
    {
        ArchiveName = archiveName;
        Model = model;
        MaterialCategory = materialCategory;
        _skeletal = new Dictionary<string, SkeletalAnim>(StringComparer.Ordinal);
        _visibility = new Dictionary<string, VisibilityAnim>(StringComparer.Ordinal);
        // Earlier sources win: the animation archive, when the model has one, before the model's own (which can hold
        // stale leftovers, e.g. MarioEye's own "Wait" visibility animation targets bones the model no longer has).
        foreach (var res in animationSources)
        {
            foreach (var anim in res.SkeletalAnims.Values)
                _skeletal.TryAdd(anim.Name, anim);
            foreach (var anim in res.BoneVisibilityAnims.Values)
                _visibility.TryAdd(anim.Name, anim);
        }
        AnimationNames = _skeletal.Keys.Order(StringComparer.Ordinal).ToList();
        VisibilityStates = _visibility.Keys.Where(name => !_skeletal.ContainsKey(name)).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Bone visibility animations that don't belong to an action (no skeletal animation shares the name): states the game
    /// sets from code alongside actions, such as CityMayor's HatOn or Mario's CapOn/HackOff.
    /// </summary>
    public IReadOnlyList<string> VisibilityStates { get; }

    /// <summary>
    /// The state a model most likely shows by default, or null to keep the bones' own visibility: the normal state among
    /// <paramref name="states"/>: a "Default" state, else not captured with the cap or hat on, else
    /// something switched on. Other names (Off, Break1, DemoStart…) are situational, so they're never picked. On a
    /// <paramref name="capturable"/> actor the cap is Mario's (CapOn adds his cap, mustache or capture eyebrows), so the
    /// normal state is the one without it.
    /// </summary>
    public static string? PickDefaultVisibilityState(IReadOnlyCollection<string> states, bool capturable = false)
    {
        string[] preferred = capturable
            ? ["Default", "HackOffCapOff", "HackOff", "CapOff", "HatOn", "HelmetOn", "On", "Show", "LightOn", "WaitVis"]
            : ["Default", "HackOffCapOn", "HackOff", "CapOn", "HatOn", "HelmetOn", "On", "Show", "LightOn", "WaitVis"];
        return preferred.FirstOrDefault(states.Contains);
    }

    public string ArchiveName { get; }
    public ModelData Model { get; }

    /// <summary>
    /// The material light category (InitMaterialLight.byml: Obj, Player, …): which of the area preset's light maps the
    /// model's materials sample.
    /// </summary>
    public string MaterialCategory { get; }

    /// <summary>Skeletal animation names, sorted.</summary>
    public IReadOnlyList<string> AnimationNames { get; }

    /// <summary>Frame count and looping of a skeletal animation without converting it.</summary>
    public (int FrameCount, bool Loop)? DescribeAnimation(string name) =>
        _skeletal.TryGetValue(name, out var anim) ? (anim.FrameCount, anim.Loop) : null;

    public SkeletalAnimation? GetAnimation(string name) =>
        _skeletal.TryGetValue(name, out var anim) ? _skeletalCache.GetOrAdd(name, _ => SkeletalAnimation.FromBfres(anim)) : null;

    public VisibilityAnimation? GetVisibilityAnimation(string name) =>
        _visibility.TryGetValue(name, out var anim) ? _visibilityCache.GetOrAdd(name, _ => VisibilityAnimation.FromBfres(anim)) : null;
}

/// <summary>A model attached to a joint of the main model (InitSubActor PartsModel + InitPartsFixInfo).</summary>
public sealed record ActorPart(string Name, ActorModel Model, string? JointName, Matrix4x4 LocalTransform);

/// <summary>
/// An actor as previewed: the main model (ObjectData/&lt;name&gt;.szs), attached part models, animations, and the
/// EffectDataBase table named by InitEffect.byml.
/// </summary>
public sealed class Actor
{
    public required string Name { get; init; }
    public required ActorModel Body { get; init; }
    public required IReadOnlyList<ActorPart> Parts { get; init; }
    public string? EffectTableName { get; init; }
    public ActorEffectTable? Effects { get; init; }

    /// <summary>Whether Mario can capture the actor, so its Cap visibility states are about Mario's cap.</summary>
    public bool Capturable { get; init; }

    /// <summary>Things that couldn't be loaded (missing part archives, unreadable textures).</summary>
    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>Actions: the body's animations plus actions that only effects refer to, sorted.</summary>
    public IReadOnlyList<string> Actions =>
        _actions ??= Body.AnimationNames
            .Concat(Effects?.Effects.SelectMany(e => e.Actions).Select(a => a.ActionName) ?? [])
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    private IReadOnlyList<string>? _actions;

    /// <summary>
    /// A model's visibility states without the actor's actions: a part's visibility animation named after an action
    /// (e.g. MarioEye's SwimHeadSliding, whose skeletal animation is the body's) plays with that action instead.
    /// </summary>
    public IReadOnlyList<string> VisibilityStates(ActorModel model)
    {
        if (_visibilityStates.TryGetValue(model, out var states))
            return states;
        var actions = Actions.ToHashSet(StringComparer.Ordinal);
        return _visibilityStates[model] = model.VisibilityStates.Where(s => !actions.Contains(s)).ToList();
    }
    private readonly Dictionary<ActorModel, IReadOnlyList<string>> _visibilityStates = new(ReferenceEqualityComparer.Instance);

    /// <summary>The state <paramref name="model"/> most likely shows by default (see <see cref="ActorModel.PickDefaultVisibilityState"/>).</summary>
    public string? DefaultVisibilityState(ActorModel model) => ActorModel.PickDefaultVisibilityState(VisibilityStates(model), Capturable);
}

/// <summary>Loads actors from ObjectData.</summary>
public static class ActorLoader
{
    /// <summary>Animation archives the game assigns in code rather than through InitModel.byml (AnimArc).</summary>
    private static readonly Dictionary<string, string> CodeAnimationArchives = new(StringComparer.Ordinal)
    {
        ["Mario"] = "PlayerAnimation",
        ["MarioHead"] = "PlayerAnimationHead",
        ["MarioFace"] = "PlayerAnimationFace",
        ["MarioEye"] = "PlayerAnimationEye",
        ["MarioHandL"] = "PlayerAnimationHandL",
        ["MarioHandR"] = "PlayerAnimationHandR",
    };

    /// <summary>Material categories the game sets in code (the archive has only a pause-menu InitMaterialLight).</summary>
    private static readonly Dictionary<string, string> CodeMaterialCategories = new(StringComparer.Ordinal)
    {
        ["Mario"] = "Player",
    };

    /// <summary>Parts the game creates in code (model archive, fix-info suffix) in addition to InitSubActor's.</summary>
    private static readonly Dictionary<string, (string Model, string Suffix)[]> CodeParts = new(StringComparer.Ordinal)
    {
        ["Mario"] = [("MarioHead", "Head")],
    };

    /// <summary>
    /// Capture targets (InitHackCap.byml) whose Cap states are their own headwear: Bowser's is his top hat (his captured
    /// form is the separate KoopaHack actor).
    /// </summary>
    private static readonly HashSet<string> OwnCapActors = new(StringComparer.Ordinal) { "Koopa" };

    /// <summary>The ObjectData archive that previews an effect table, or null (stage-only effects have no model).</summary>
    public static string? FindArchive(GameRomFs romFs, string effectTableName) =>
        File.Exists(ArchivePath(romFs, effectTableName)) ? effectTableName : null;

    public static Actor Load(GameRomFs romFs, EffectDatabase database, string archiveName)
    {
        var warnings = new List<string>();
        var archive = SarcArchive.Open(ArchivePath(romFs, archiveName));
        var body = LoadModel(romFs, archiveName, archive, warnings)
                   ?? throw new InvalidDataException($"{archiveName}.szs has no model.");

        string? effectTable = Hash(archive, "InitEffect.byml")?.GetString("Name");
        var parts = new List<ActorPart>();
        var creators = Hash(archive, "InitSubActor.byml")?.GetList("CreatorList").Hashes() ?? [];
        var partSpecs = creators
            .Where(c => c.GetString("ClassName") == "PartsModel" && c.GetString("ModelName") != null)
            .Select(c => (Model: c.GetString("ModelName")!, Suffix: c.GetString("FixFileSuffixName")))
            .Concat(CodeParts.GetValueOrDefault(archiveName, []).Select(p => (p.Model, Suffix: (string?)p.Suffix)));
        foreach (var (model, suffix) in partSpecs)
        {
            if (!File.Exists(ArchivePath(romFs, model)))
            {
                warnings.Add($"Part {model}: no ObjectData/{model}.szs");
                continue;
            }
            try
            {
                var partArchive = SarcArchive.Open(ArchivePath(romFs, model));
                var partModel = LoadModel(romFs, model, partArchive, warnings);
                if (partModel == null)
                    continue;
                var fix = suffix != null ? Hash(archive, $"InitPartsFixInfo{suffix}.byml") : null;
                parts.Add(new ActorPart(model, partModel, fix?.GetString("JointName"), FixTransform(fix)));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
            {
                warnings.Add($"Part {model}: {ex.Message}");
            }
        }

        return new Actor
        {
            Name = archiveName,
            Body = body,
            Parts = parts,
            EffectTableName = effectTable,
            Effects = effectTable != null ? database.Actors.FirstOrDefault(a => a.ActorName == effectTable) : null,
            Capturable = archive.Find("InitHackCap.byml") != null && !OwnCapActors.Contains(archiveName),
            Warnings = warnings,
        };
    }

    private static string ArchivePath(GameRomFs romFs, string name) => Path.Combine(romFs.ObjectDataDirectory, name + ".szs");

    private static IReadOnlyDictionary<string, object?>? Hash(SarcArchive archive, string file) =>
        archive.Find(file) is { } entry ? BymlReader.Parse(entry.Data.ToArray()) as IReadOnlyDictionary<string, object?> : null;

    private static ResFile? OpenBfres(SarcArchive archive) =>
        archive.Entries.FirstOrDefault(e => e.Name.EndsWith(".bfres", StringComparison.Ordinal)) is { } entry
            ? new ResFile(new MemoryStream(entry.Data.ToArray()))
            : null;

    private static ActorModel? LoadModel(GameRomFs romFs, string name, SarcArchive archive, List<string> warnings)
    {
        var res = OpenBfres(archive);
        if (res == null || res.Models.Count == 0)
        {
            warnings.Add($"{name}: no model in the archive");
            return null;
        }

        var initModel = Hash(archive, "InitModel.byml");
        var textures = new Dictionary<string, TextureEntry>(StringComparer.Ordinal);
        AddTextures(res, textures);
        if (initModel?.GetString("TextureArc") is { } textureArc)
        {
            if (TryOpenArchiveBfres(romFs, textureArc) is { } textureRes)
                AddTextures(textureRes, textures);
            else
                warnings.Add($"{name}: texture archive {textureArc} not found");
        }

        var sources = new List<ResFile>();
        string? animArc = initModel?.GetString("AnimArc") ?? CodeAnimationArchives.GetValueOrDefault(name);
        if (animArc != null)
        {
            if (TryOpenArchiveBfres(romFs, animArc) is { } animRes)
                sources.Add(animRes);
            else
                warnings.Add($"{name}: animation archive {animArc} not found");
        }
        sources.Add(res);

        var model = ModelData.Load(res.Models[0], textureName => textures.GetValueOrDefault(textureName));
        foreach (var material in model.Materials.Where(m => m.Albedo == null))
            warnings.Add($"{name}: material {material.Name} has no albedo texture");
        string category = Hash(archive, "InitMaterialLight.byml")?.GetString("Category")
                          ?? CodeMaterialCategories.GetValueOrDefault(name) ?? Graphics.GraphicsValues.DefaultCategory;
        return new ActorModel(name, model, sources, category);
    }

    private static ResFile? TryOpenArchiveBfres(GameRomFs romFs, string name)
    {
        string path = ArchivePath(romFs, name);
        return File.Exists(path) ? OpenBfres(SarcArchive.Open(path)) : null;
    }

    private static void AddTextures(ResFile res, Dictionary<string, TextureEntry> textures)
    {
        int index = textures.Count;
        foreach (var texture in res.Textures.Values.OfType<SwitchTexture>())
            textures.TryAdd(texture.Name, TextureEntry.FromBntx(texture.Texture, index++));
    }

    /// <summary>InitPartsFixInfo: local scale (if UseLocalScale), rotation in degrees (XYZ) and translation, relative to the joint.</summary>
    private static Matrix4x4 FixTransform(IReadOnlyDictionary<string, object?>? fix)
    {
        if (fix == null)
            return Matrix4x4.Identity;
        Vector3 Vec(string key, Vector3 fallback) => fix.GetHash(key) is { } v
            ? new Vector3(v.GetFloat("X") ?? fallback.X, v.GetFloat("Y") ?? fallback.Y, v.GetFloat("Z") ?? fallback.Z)
            : fallback;
        var scale = fix.GetBool("UseLocalScale") == true ? Vec("LocalScale", Vector3.One) : Vector3.One;
        var rotate = Vec("LocalRotate", Vector3.Zero) * (MathF.PI / 180);
        var translate = Vec("LocalTrans", Vector3.Zero);
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(BoneTransform.FromEulerXyz(rotate)) * Matrix4x4.CreateTranslation(translate);
    }
}
