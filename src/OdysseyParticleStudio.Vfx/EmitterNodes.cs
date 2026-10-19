using EffectLibrary.EFT2;

namespace OdysseyParticleStudio.Vfx;

/// <summary>An emitter set (ESET) inside a <see cref="PtclResource"/>.</summary>
public sealed class EmitterSetNode
{
    public PtclResource Resource { get; }
    public int Index { get; }
    public EmitterSet Set { get; }
    public string Name => Set.Name;

    /// <summary>Top-level emitters, in file order.</summary>
    public IReadOnlyList<EmitterNode> Emitters { get; }

    /// <summary>Every emitter including child emitters, depth-first.</summary>
    public IReadOnlyList<EmitterNode> AllEmitters { get; }

    internal EmitterSetNode(PtclResource resource, int index, EmitterSet set)
    {
        Resource = resource;
        Index = index;
        Set = set;

        var all = new List<EmitterNode>();
        Emitters = set.Emitters.Select((e, i) => new EmitterNode(this, null, i, e, all)).ToList();
        AllEmitters = all;
    }

    public override string ToString() => Name;
}

/// <summary>An emitter (EMTR) or child emitter.</summary>
public sealed class EmitterNode
{
    public EmitterSetNode Set { get; }
    public EmitterNode? Parent { get; }
    public int Index { get; }
    public Emitter Emitter { get; }
    public EmitterData Data => Emitter.Data;
    public string Name => Emitter.Name;
    public IReadOnlyList<EmitterNode> Children { get; }
    public int Depth => Parent == null ? 0 : Parent.Depth + 1;
    public bool IsChild => Parent != null;

    /// <summary>"SetName/Emitter/Child", unique within a resource.</summary>
    public string Path => Parent == null ? $"{Set.Name}/{Name}" : $"{Parent.Path}/{Name}";

    internal EmitterNode(EmitterSetNode set, EmitterNode? parent, int index, Emitter emitter, List<EmitterNode> all)
    {
        Set = set;
        Parent = parent;
        Index = index;
        Emitter = emitter;
        all.Add(this);
        Children = emitter.Children.Select((c, i) => new EmitterNode(set, this, i, c, all)).ToList();
    }

    private IReadOnlyList<SubSectionInfo>? _subSections;

    /// <summary>The emitter's attribute sub-sections (EA** animations, fields, plugins, custom data) with their magic.</summary>
    public IReadOnlyList<SubSectionInfo> SubSections => _subSections ??=
        Emitter.SubSections.Select(s => new SubSectionInfo(SectionMagic.Of(s), s)).ToList();

    /// <summary>Texture samplers that reference a texture, with their slot index.</summary>
    public IEnumerable<(int Slot, TextureSampler Sampler, TextureEntry? Texture)> UsedSamplers()
    {
        var samplers = Data.GetSamplers();
        for (int i = 0; i < samplers.Count; i++)
        {
            var s = samplers[i];
            if (s == null || s.TextureID == 0 || s.TextureID == ulong.MaxValue)
                continue;
            yield return (i, s, Set.Resource.FindTexture(s.TextureID));
        }
    }

    /// <summary>Primitive used as the particle mesh (ParticleData.PrimitiveID), if any.</summary>
    public PrimitiveEntry? ParticlePrimitive => FindPrimitive(Data.ParticleData.PrimitiveID);

    /// <summary>Primitive used as the emitter volume shape (ShapeInfo.PrimitiveIndex), if any.</summary>
    public PrimitiveEntry? VolumePrimitive => FindPrimitive(Data.ShapeInfo.PrimitiveIndex);

    private PrimitiveEntry? FindPrimitive(ulong id) =>
        id == 0 || id == ulong.MaxValue ? null : Set.Resource.FindPrimitive(id);

    public override string ToString() => Path;
}
