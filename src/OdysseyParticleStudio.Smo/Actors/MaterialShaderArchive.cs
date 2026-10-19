using System.Collections.Concurrent;
using BfresLibrary;
using OdysseyParticleStudio.Formats;
using ShaderLibrary;

namespace OdysseyParticleStudio.Smo.Actors;

/// <summary>An alRenderMaterial program chosen for one material and skinning count.</summary>
public sealed record MaterialProgram(ShaderModel Model, int Index);

/// <summary>
/// SMO's model material shaders: <c>ShaderData/alRenderMaterial.szs</c> holds alRenderMaterial.bfsha (≈18,000 programs,
/// one per option combination in use) next to a one-program "Uber" archive. A material's program is found from its
/// shader options plus the options the game sets at runtime (as Cafe Shader Studio does).
/// </summary>
public sealed class MaterialShaderArchive
{
    /// <summary>Runtime options, fixed for the preview (no footprints, captures, motion vectors; LOD 0).</summary>
    private static readonly (string Name, string Value)[] RuntimeOptions =
    [
        ("enable_compose_footprint", "0"), ("enable_compose_capture", "0"), ("enable_add_stain_proc_texture_3d", "0"),
        ("compose_prog_texture0", "0"), ("enable_parallax_cubemap", "0"), ("is_output_motion_vec", "0"),
        ("material_lod_level", "0"), ("system_id", "0"),
    ];

    private readonly BfshaFile _file;
    private readonly ConcurrentDictionary<string, MaterialProgram?> _programs = new();

    private MaterialShaderArchive(string name, BfshaFile file)
    {
        Name = name;
        _file = file;
    }

    public string Name { get; }

    public static MaterialShaderArchive Load(GameRomFs romFs, string name = "alRenderMaterial")
    {
        var sarc = SarcArchive.Open(Path.Combine(romFs.Root, "ShaderData", name + ".szs"));
        var entry = sarc.Find(name + ".bfsha") ?? throw new InvalidDataException($"{name}.szs has no {name}.bfsha");
        return new MaterialShaderArchive(name, new BfshaFile(new MemoryStream(entry.Data.ToArray())));
    }

    /// <summary>The program for a material drawn on a shape with <paramref name="skinCount"/> weights per vertex, or null.</summary>
    public MaterialProgram? Find(Material material, int skinCount)
    {
        var assign = material.ShaderAssign;
        if (assign == null || assign.ShaderArchiveName != Name || !_file.ShaderModels.TryGetValue(assign.ShadingModelName, out var model))
            return null;

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < assign.ShaderOptions.Count; i++)
            options[assign.ShaderOptions.GetKey(i)] = assign.ShaderOptions[i].String;
        options["cSkinWeightNum"] = skinCount.ToString();
        foreach (var (name, value) in RuntimeOptions)
            options[name] = value;
        // Only options this shader model knows take part in the lookup.
        var known = options.Where(o => model.StaticOptions.ContainsKey(o.Key) || model.DynamicOptions.ContainsKey(o.Key))
            .OrderBy(o => o.Key, StringComparer.Ordinal).ToList();

        string key = model.Name + "|" + string.Join(";", known.Select(o => o.Key + "=" + o.Value));
        return _programs.GetOrAdd(key, _ =>
        {
            int index;
            lock (_file)
                index = model.GetProgramIndex(known.ToDictionary(o => o.Key, o => o.Value));
            return index >= 0 ? new MaterialProgram(model, index) : null;
        });
    }

    /// <summary>Whether a material's options make it translucent (cRenderType other than 0).</summary>
    public static bool IsTranslucent(Material material) =>
        material.ShaderAssign?.ShaderOptions is { } options && options.TryGetValue("cRenderType", out var type) && type.String != "0";
}
