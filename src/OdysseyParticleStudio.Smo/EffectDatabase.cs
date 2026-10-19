using System.Numerics;
using OdysseyParticleStudio.Formats;

namespace OdysseyParticleStudio.Smo;

/// <summary>One emitter-set resource an actor effect can spawn. Several entries with different <see cref="MaterialType"/> pick a variant by floor material.</summary>
public sealed record EffectResourceRef(
    string ResourceName,
    string? MaterialType,
    string? JointName,
    Vector3? PosOffset,
    float? Scale,
    float? ParticleScale,
    Vector4? Color);

/// <summary>Starts (and optionally stops) an effect while the actor plays an animation/action.</summary>
public sealed record EffectAction(string ActionName, int StartFrame, int? EndFrame, bool KeepEmitter);

/// <summary>Starts an effect from a named hit reaction (HitReactionList).</summary>
public sealed record EffectHitReaction(string ReactionName, float PosOffsetBetweenSensors);

/// <summary>An entry of an actor's EffectList (al::EffectKeeper user data).</summary>
public sealed class ActorEffect
{
    public required ActorEffectTable Owner { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyList<EffectResourceRef> Resources { get; init; }
    public required IReadOnlyList<EffectAction> Actions { get; init; }
    public required IReadOnlyList<EffectHitReaction> HitReactions { get; init; }

    /// <summary>Keys stored as the string "o" (an "on" flag), e.g. EmitTrans, FollowRotate, DeleteAtClipping.</summary>
    public required IReadOnlySet<string> Flags { get; init; }

    public string? JointName { get; init; }
    public Vector3? PosOffset { get; init; }
    public Vector3? Rotate { get; init; }
    public float? Scale { get; init; }
    public float? ParticleScale { get; init; }
    public float? EmitRatio { get; init; }
    public float? FarClipDistance { get; init; }
    public int? ForceCalcFrame { get; init; }
    public Vector4? Color { get; init; }
    public string? DrawCategory { get; init; }

    /// <summary>The parsed BYML hash, for fields not modelled above.</summary>
    public required IReadOnlyDictionary<string, object?> Raw { get; init; }

    public override string ToString() => $"{Owner.ActorName}/{Name}";
}

/// <summary>EffectDataBase/&lt;Actor&gt;.byml: the effects an actor can play.</summary>
public sealed class ActorEffectTable
{
    public required string ActorName { get; init; }
    public IReadOnlyList<ActorEffect> Effects { get; internal set; } = [];
    public required IReadOnlyList<string> MatrixList { get; init; }
    public int? UpdatedCount { get; init; }

    public override string ToString() => ActorName;
}

/// <summary>Parsed EffectDataBase.szs.</summary>
public sealed class EffectDatabase
{
    public IReadOnlyList<ActorEffectTable> Actors { get; }

    /// <summary>Draw category names from DrawCategoryList.byml (the one file with an array root).</summary>
    public IReadOnlyList<string> DrawCategories { get; }

    public IReadOnlyList<string> Warnings { get; }

    public static EffectDatabase Empty { get; } = new([], [], []);

    private EffectDatabase(List<ActorEffectTable> actors, List<string> categories, List<string> warnings)
    {
        Actors = actors;
        DrawCategories = categories;
        Warnings = warnings;
    }

    public static EffectDatabase Load(string szsPath) => Load(SarcArchive.Open(szsPath));

    public static EffectDatabase Load(SarcArchive archive)
    {
        var actors = new List<ActorEffectTable>();
        var categories = new List<string>();
        var warnings = new List<string>();

        foreach (var entry in archive.Entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            string actorName = Path.GetFileNameWithoutExtension(entry.Name);
            object? root;
            try
            {
                root = BymlReader.Parse(entry.Data.ToArray());
            }
            catch (Exception ex)
            {
                warnings.Add($"{entry.Name}: {ex.Message}");
                continue;
            }

            switch (root)
            {
                case Dictionary<string, object?> hash:
                    actors.Add(ParseTable(actorName, hash));
                    break;
                case List<object?> list when actorName == "DrawCategoryList":
                    categories.AddRange(list.Hashes().Select(h => h.GetString("CategoryName")).OfType<string>());
                    break;
                default:
                    warnings.Add($"{entry.Name}: unexpected root ({root?.GetType().Name ?? "null"}).");
                    break;
            }
        }
        return new EffectDatabase(actors, categories, warnings);
    }

    private static ActorEffectTable ParseTable(string actorName, IReadOnlyDictionary<string, object?> root)
    {
        var table = new ActorEffectTable
        {
            ActorName = actorName,
            MatrixList = root.GetList("MatrixList").OfType<string>().ToList(),
            UpdatedCount = root.GetInt("UpdatedCt"),
        };
        table.Effects = root.GetList("EffectList").Hashes().Select(h => ParseEffect(table, h)).ToList();
        return table;
    }

    private static ActorEffect ParseEffect(ActorEffectTable owner, IReadOnlyDictionary<string, object?> h) => new()
    {
        Owner = owner,
        Name = h.GetString("EffectName") ?? "(unnamed)",
        Resources = h.GetList("ResourceList").Hashes().Select(r => new EffectResourceRef(
            r.GetString("ResourceName") ?? "",
            r.GetString("MaterialType"),
            r.GetString("JointName"),
            ReadVector3(r.GetHash("PosOffset")),
            r.GetFloat("Scale"),
            r.GetFloat("ParticleScale"),
            ReadColor(r.GetHash("Color")))).ToList(),
        Actions = h.GetList("ActionList").Hashes().Select(a => new EffectAction(
            a.GetString("ActionName") ?? "",
            a.GetInt("StartFrame") ?? 0,
            a.GetInt("EndFrame"),
            a.GetBool("KeepEmitter") ?? false)).ToList(),
        HitReactions = h.GetList("HitReactionList").Hashes().Select(r => new EffectHitReaction(
            r.GetString("ReactionName") ?? "",
            r.GetFloat("PosOffsetBetweenSensors") ?? 0)).ToList(),
        Flags = h.Where(kv => kv.Value is "o").Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal),
        JointName = h.GetString("JointName"),
        PosOffset = ReadVector3(h.GetHash("PosOffset")),
        Rotate = ReadVector3(h.GetHash("Rotate")),
        Scale = h.GetFloat("Scale"),
        ParticleScale = h.GetFloat("ParticleScale"),
        EmitRatio = h.GetFloat("EmitRatio"),
        FarClipDistance = h.GetFloat("FarClipDistance"),
        ForceCalcFrame = h.GetInt("ForceCalcFrame"),
        Color = ReadColor(h.GetHash("Color")),
        DrawCategory = h.GetString("DrawCategory"),
        Raw = h,
    };

    private static Vector3? ReadVector3(IReadOnlyDictionary<string, object?>? h) =>
        h == null ? null : new Vector3(h.GetFloat("X") ?? 0, h.GetFloat("Y") ?? 0, h.GetFloat("Z") ?? 0);

    private static Vector4? ReadColor(IReadOnlyDictionary<string, object?>? h) =>
        h == null ? null : new Vector4(h.GetFloat("R") ?? 1, h.GetFloat("G") ?? 1, h.GetFloat("B") ?? 1, h.GetFloat("A") ?? 1);
}
