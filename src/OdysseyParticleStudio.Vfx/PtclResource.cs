using System.Diagnostics;
using EffectLibrary.EFT2;
using Syroot.NintenTools.NSW.Bntx;

namespace OdysseyParticleStudio.Vfx;

/// <summary>Which ptcl file a resource came from. SMO loads a base file plus a smaller patch file.</summary>
public enum PtclSource
{
    Base,
    Patch,
}

/// <summary>
/// One loaded VFXB (.ptcl) file with lookup tables for its emitter sets, textures and primitives.
/// Wraps <see cref="PtclFile"/> from EffectLibrary without copying its data.
/// </summary>
public sealed class PtclResource
{
    private readonly Dictionary<ulong, TextureEntry> _texturesById = new();
    private readonly Dictionary<ulong, PrimitiveEntry> _primitivesById = new();
    private readonly Dictionary<string, EmitterSetNode> _setsByName = new(StringComparer.Ordinal);

    public PtclSource Source { get; }
    public string Label { get; }
    public PtclFile File { get; }
    public int VfxVersion => File.Header.VFXVersion;
    public int GraphicsApiVersion => File.Header.GraphicsAPIVersion;
    public TimeSpan LoadTime { get; }

    public IReadOnlyList<EmitterSetNode> EmitterSets { get; }
    public IReadOnlyList<TextureEntry> Textures { get; }
    public IReadOnlyList<PrimitiveEntry> Primitives { get; }

    public int ShaderVariationCount => File.Shaders?.BnshFile?.Variations?.Count ?? 0;
    public int ComputeShaderVariationCount => File.Shaders?.ComputeShader?.BnshFile?.Variations?.Count ?? 0;
    public int EmitterCount { get; }

    private PtclResource(PtclFile file, PtclSource source, string label, TimeSpan loadTime)
    {
        File = file;
        Source = source;
        Label = label;
        LoadTime = loadTime;

        var sets = new List<EmitterSetNode>(file.EmitterList.EmitterSets.Count);
        for (int i = 0; i < file.EmitterList.EmitterSets.Count; i++)
        {
            var node = new EmitterSetNode(this, i, file.EmitterList.EmitterSets[i]);
            sets.Add(node);
            _setsByName.TryAdd(node.Name, node);
        }
        EmitterSets = sets;
        EmitterCount = sets.Sum(s => s.AllEmitters.Count);

        Textures = BuildTextures(file);
        foreach (var t in Textures)
            _texturesById.TryAdd(t.Id, t);

        Primitives = BuildPrimitives(file);
        foreach (var p in Primitives)
            _primitivesById.TryAdd(p.Id, p);
    }

    public static PtclResource Load(byte[] ptcl, PtclSource source, string label)
    {
        var sw = Stopwatch.StartNew();
        var file = new PtclFile(new LenientMemoryStream(ptcl));
        return new PtclResource(file, source, label, sw.Elapsed);
    }

    public EmitterSetNode? FindEmitterSet(string name) => _setsByName.GetValueOrDefault(name);
    public TextureEntry? FindTexture(ulong id) => _texturesById.GetValueOrDefault(id);
    public PrimitiveEntry? FindPrimitive(ulong id) => _primitivesById.GetValueOrDefault(id);

    public ShaderLibrary.BnshFile.ShaderVariation? GetShaderVariation(int index) =>
        index >= 0 && index < ShaderVariationCount ? File.Shaders.BnshFile.Variations[index] : null;

    public ShaderLibrary.BnshFile.ShaderVariation? GetComputeShaderVariation(int index) =>
        index >= 0 && index < ComputeShaderVariationCount ? File.Shaders.ComputeShader.BnshFile.Variations[index] : null;

    private List<TextureEntry> BuildTextures(PtclFile file)
    {
        var result = new List<TextureEntry>();
        var bntx = file.Textures?.BntxFile;
        if (bntx == null)
            return result;

        var byName = new Dictionary<string, Texture>(StringComparer.Ordinal);
        foreach (var tex in bntx.Textures)
            byName.TryAdd(tex.Name, tex);

        foreach (var desc in file.Textures!.TexDescTable.Descriptors)
        {
            if (byName.TryGetValue(desc.Name, out var tex))
                result.Add(new TextureEntry(this, result.Count, desc.ID, tex));
        }
        return result;
    }

    private List<PrimitiveEntry> BuildPrimitives(PtclFile file)
    {
        var result = new List<PrimitiveEntry>();

        // G3PR: primitives stored as models inside an embedded BFRES, matched to descriptors by index.
        var g3 = file.Primitives;
        if (g3?.ResFile != null)
        {
            for (int i = 0; i < g3.PrimDescTable.Descriptors.Count && i < g3.ResFile.Models.Count; i++)
            {
                var model = g3.ResFile.Models[i];
                result.Add(PrimitiveEntry.FromModel(this, result.Count, g3.PrimDescTable.Descriptors[i].ID, model));
            }
        }

        // PRMA/PRIM: the older raw-vertex-array primitive format.
        if (file.PrimitiveList?.Primtitives != null)
        {
            foreach (var prim in file.PrimitiveList.Primtitives)
            {
                var entry = PrimitiveEntry.FromLegacy(this, result.Count, prim);
                if (entry != null)
                    result.Add(entry);
            }
        }
        return result;
    }

    public override string ToString() => Label;
}
