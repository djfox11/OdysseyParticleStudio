using System.Diagnostics;
using System.Text.RegularExpressions;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Smo.Actors;
using OdysseyParticleStudio.Vfx.Shaders;

namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// <c>--shader-check N</c>: translates, prepares and compiles N of the shader variations emitters use (spread across
/// the catalog) in the real GL context, then prints how many compile and a histogram of the errors.
/// </summary>
public static partial class ShaderCheck
{
    public static void Run(EffectCatalog catalog, int count)
    {
        var variations = catalog.Resources
            .SelectMany(r => r.EmitterSets.SelectMany(s => s.AllEmitters).Select(e => (Resource: r, Index: e.Data.ShaderReferences.ShaderIndex, e.Path)))
            .GroupBy(v => (v.Resource, v.Index))
            .Select(g => g.First())
            .ToList();
        int step = Math.Max(1, variations.Count / Math.Max(1, count));
        var sample = variations.Where((_, i) => i % step == 0).Take(count).ToList();

        var errors = new Dictionary<string, List<string>>();
        int ok = 0, gbuffer = 0;
        var sw = Stopwatch.StartNew();
        TimeSpan translate = default, compile = default;
        foreach (var (resource, index, path) in sample)
        {
            try
            {
                long t0 = sw.ElapsedTicks;
                var source = GameShaderSource.Create(ShaderTranslator.TranslateCached(resource, index));
                long t1 = sw.ElapsedTicks;
                using var program = GameShaderCache.Compile(source);
                translate += TimeSpan.FromTicks((t1 - t0) * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
                compile += TimeSpan.FromTicks((sw.ElapsedTicks - t1) * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
                ok++;
                if (source.WritesGBuffer) gbuffer++;
            }
            catch (Exception ex)
            {
                string key = LineNumber().Replace(ex.Message, "");
                if (!errors.TryGetValue(key, out var list))
                    errors[key] = list = [];
                list.Add($"{path} (#{index})");
            }
        }

        Console.WriteLine($"Shader check: {ok}/{sample.Count} variations compiled ({gbuffer} G-buffer) of {variations.Count} in use, {sw.Elapsed.TotalSeconds:0.0}s (translate {translate.TotalSeconds:0.0}s, GL compile {compile.TotalSeconds:0.0}s)");
        foreach (var (error, examples) in errors.OrderByDescending(e => e.Value.Count))
            Console.WriteLine($"  {examples.Count,4} × {error}\n         e.g. {string.Join(", ", examples.Take(3))}");
    }

    /// <summary>Actors whose model materials <c>--shader-check</c> also compiles (a spread of SMO's material types).</summary>
    private static readonly string[] MaterialActors =
    [
        "Mario", "MarioHead", "MarioFace", "MarioEye", "MarioHandL", "Kuribo", "KuriboWing", "Koopa", "Peach", "CapManHero",
        "Killer", "Pukupuku", "BossForest", "BossKnuckle", "Tsukkun", "Frog", "Wanwan", "Shine", "Coin", "Moon",
    ];

    /// <summary>Translates, prepares and compiles the alRenderMaterial program of every material of <see cref="MaterialActors"/>.</summary>
    public static void RunMaterials(EffectCatalog catalog)
    {
        var sw = Stopwatch.StartNew();
        var archive = MaterialShaderArchive.Load(catalog.RomFs);
        var errors = new Dictionary<string, List<string>>();
        int ok = 0, total = 0, unmatched = 0;
        var compiled = new HashSet<(object, int)>();
        foreach (string name in MaterialActors.Where(a => ActorLoader.FindArchive(catalog.RomFs, a) != null))
        {
            var actor = ActorLoader.Load(catalog.RomFs, catalog.Database, name);
            foreach (var model in new[] { actor.Body.Model }.Concat(actor.Parts.Select(p => p.Model.Model)))
            {
                foreach (var mesh in model.Meshes)
                {
                    var material = model.Source!.Materials[mesh.Source!.MaterialIndex];
                    var program = archive.Find(material, mesh.Source.VertexSkinCount);
                    if (program == null) { unmatched++; continue; }
                    if (!compiled.Add((program.Model, program.Index)))
                        continue;
                    total++;
                    try
                    {
                        var source = MaterialShaderSource.Create(ShaderTranslator.Translate(program.Model.GetVariation(program.Index), program.Index, compute: false));
                        using var gl = GameShaderCache.Compile(source);
                        ok++;
                    }
                    catch (Exception ex)
                    {
                        string key = LineNumber().Replace(ex.Message, "");
                        if (!errors.TryGetValue(key, out var list))
                            errors[key] = list = [];
                        list.Add($"{name}/{material.Name}");
                    }
                }
            }
        }
        Console.WriteLine($"Material check: {ok}/{total} programs compiled, {unmatched} materials without a program, {sw.Elapsed.TotalSeconds:0.0}s");
        foreach (var (error, examples) in errors.OrderByDescending(e => e.Value.Count))
            Console.WriteLine($"  {examples.Count,4} × {error}\n         e.g. {string.Join(", ", examples.Take(3))}");
    }

    [GeneratedRegex(@"\d+\(\d+\) : ")]
    private static partial Regex LineNumber();
}
