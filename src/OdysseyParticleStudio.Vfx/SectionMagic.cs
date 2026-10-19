using System.Reflection;
using EffectLibrary.EFT2;

namespace OdysseyParticleStudio.Vfx;

/// <summary>An emitter sub-section together with its four-character magic and catalog description.</summary>
public sealed record SubSectionInfo(string Magic, EmitterSubSection Section)
{
    public SectionDescription Description => SectionCatalog.Describe(Magic);
    public int DataSize => Section.Data?.Length ?? 0;
}

/// <summary>Reads a section's magic. EffectLibrary keeps section headers internal, so this is the one place that reflects into it.</summary>
public static class SectionMagic
{
    private static readonly FieldInfo HeaderField =
        typeof(SectionBase).GetField("Header", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new MissingFieldException(nameof(SectionBase), "Header");

    public static string Of(SectionBase section) =>
        HeaderField.GetValue(section) is SectionHeader header ? header.Magic.ToString() : "????";
}
