namespace OdysseyParticleStudio.Vfx;

public enum SectionCategory
{
    Container,
    EmitterAnimation,
    Field,
    Plugin,
    CustomData,
    Resource,
    Unknown,
}

/// <summary>
/// How sure we are about a section's meaning. Names marked <see cref="Guess"/> are inferred from
/// naming patterns and nn::vfx symbol names, and still need confirming through reverse engineering.
/// </summary>
public enum NameConfidence
{
    Known,
    Likely,
    Guess,
}

public sealed record SectionDescription(string Magic, SectionCategory Category, string Name, NameConfidence Confidence)
{
    public string DisplayName => Confidence switch
    {
        NameConfidence.Known => Name,
        NameConfidence.Likely => Name + " (likely)",
        _ => Name + " (?)",
    };
}

/// <summary>Human-readable names for VFXB section magics.</summary>
public static class SectionCatalog
{
    private static readonly Dictionary<string, SectionDescription> Entries = new SectionDescription[]
    {
        new("ESTA", SectionCategory.Container, "Emitter set array", NameConfidence.Known),
        new("ESET", SectionCategory.Container, "Emitter set", NameConfidence.Known),
        new("EMTR", SectionCategory.Container, "Emitter", NameConfidence.Known),
        new("GRTF", SectionCategory.Resource, "Textures (BNTX)", NameConfidence.Known),
        new("GTNT", SectionCategory.Resource, "Texture descriptor table", NameConfidence.Known),
        new("PRMA", SectionCategory.Resource, "Primitive array (legacy)", NameConfidence.Known),
        new("PRIM", SectionCategory.Resource, "Primitive (legacy)", NameConfidence.Known),
        new("G3PR", SectionCategory.Resource, "Primitives (BFRES)", NameConfidence.Known),
        new("G3NT", SectionCategory.Resource, "Primitive descriptor table", NameConfidence.Known),
        new("GRSN", SectionCategory.Resource, "Shaders (BNSH)", NameConfidence.Known),
        new("GRSC", SectionCategory.Resource, "Compute shaders (BNSH)", NameConfidence.Known),

        // Emitter animations ("EA**"): keyframed in frames of emitter time. Roles were identified by matching
        // key values against the emitter's base fields across SMO (e.g. EATR keys equal Emission.Rate, EAER keys
        // equal EmitterInfo.Rotate in degrees); the EA + E(mitter) + T/R/S naming pattern gives EAES/EASS.
        new("EAA0", SectionCategory.EmitterAnimation, "Emitter alpha 0", NameConfidence.Likely),
        new("EAA1", SectionCategory.EmitterAnimation, "Emitter alpha 1", NameConfidence.Likely),
        new("EAC0", SectionCategory.EmitterAnimation, "Emitter colour 0", NameConfidence.Likely),
        new("EAC1", SectionCategory.EmitterAnimation, "Emitter colour 1", NameConfidence.Likely),
        new("EATR", SectionCategory.EmitterAnimation, "Emission rate", NameConfidence.Likely),
        new("EAET", SectionCategory.EmitterAnimation, "Emitter translation", NameConfidence.Likely),
        new("EAER", SectionCategory.EmitterAnimation, "Emitter rotation (degrees)", NameConfidence.Likely),
        new("EAES", SectionCategory.EmitterAnimation, "Emitter scale", NameConfidence.Guess),
        new("EASS", SectionCategory.EmitterAnimation, "Emitter shape scale", NameConfidence.Guess),
        new("EASL", SectionCategory.EmitterAnimation, "Particle scale", NameConfidence.Likely),
        new("EAPL", SectionCategory.EmitterAnimation, "Particle life", NameConfidence.Guess),
        new("EAOV", SectionCategory.EmitterAnimation, "Omnidirectional velocity", NameConfidence.Likely),
        new("EADV", SectionCategory.EmitterAnimation, "Directional velocity", NameConfidence.Likely),
        new("EAGV", SectionCategory.EmitterAnimation, "Gravity", NameConfidence.Guess),

        // Fields: per-particle forces applied during simulation.
        new("FRND", SectionCategory.Field, "Random (smooth)", NameConfidence.Guess),
        new("FRN1", SectionCategory.Field, "Random", NameConfidence.Likely),
        new("FMAG", SectionCategory.Field, "Magnet", NameConfidence.Likely),
        new("FSPN", SectionCategory.Field, "Spin", NameConfidence.Likely),
        new("FCLN", SectionCategory.Field, "Curl noise", NameConfidence.Likely),
        new("FCOV", SectionCategory.Field, "Convergence", NameConfidence.Likely),
        new("FPAD", SectionCategory.Field, "Position add", NameConfidence.Likely),
        new("FCSF", SectionCategory.Field, "Unknown field", NameConfidence.Guess),
        new("FCOL", SectionCategory.Field, "Collision", NameConfidence.Likely),

        // Emitter plugins (nn::vfx has ConnectionStripe/Stripe/SuperStripe/AreaLoop systems).
        new("EP01", SectionCategory.Plugin, "Connection stripe", NameConfidence.Guess),
        new("EP02", SectionCategory.Plugin, "Stripe", NameConfidence.Guess),
        new("EP03", SectionCategory.Plugin, "Super stripe", NameConfidence.Guess),
        new("EP04", SectionCategory.Plugin, "Area loop", NameConfidence.Guess),

        new("CSDP", SectionCategory.CustomData, "Custom shader parameters", NameConfidence.Guess),
        new("CUDP", SectionCategory.CustomData, "Custom user data", NameConfidence.Guess),
        new("CADP", SectionCategory.CustomData, "Custom action parameters", NameConfidence.Guess),
    }.ToDictionary(e => e.Magic, StringComparer.Ordinal);

    public static SectionDescription Describe(string magic) =>
        Entries.GetValueOrDefault(magic) ?? new SectionDescription(magic, SectionCategory.Unknown, "Unknown section", NameConfidence.Guess);
}
