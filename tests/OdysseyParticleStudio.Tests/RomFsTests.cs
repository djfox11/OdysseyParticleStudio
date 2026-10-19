using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Vfx;
using OdysseyParticleStudio.Vfx.Shaders;
using OdysseyParticleStudio.Vfx.Textures;
using Xunit;
using Xunit.Abstractions;

namespace OdysseyParticleStudio.Tests;

/// <summary>
/// Locates a local SMO romfs dump for integration tests: the OPS_ROMFS environment variable,
/// or the developer's default dump location. Tests are skipped when none is found.
/// </summary>
public static class TestRomFs
{
    private const string DefaultDump = @"D:\The Models Resource\Game Dumps\Super Mario Odyssey";

    public static readonly GameRomFs? RomFs =
        GameRomFs.TryOpen(Environment.GetEnvironmentVariable("OPS_ROMFS"), out _) ?? GameRomFs.TryOpen(DefaultDump, out _);
}

public sealed class RomFsFactAttribute : FactAttribute
{
    public RomFsFactAttribute()
    {
        if (TestRomFs.RomFs == null)
            Skip = "No SMO romfs dump found (set OPS_ROMFS).";
    }
}

public sealed class CatalogFixture
{
    private readonly Lazy<EffectCatalog> _catalog = new(() => EffectCatalog.Load(TestRomFs.RomFs!));
    public EffectCatalog Catalog => _catalog.Value;
}

public class RomFsTests(CatalogFixture fixture, ITestOutputHelper output) : IClassFixture<CatalogFixture>
{
    private EffectCatalog Catalog => fixture.Catalog;

    [RomFsFact]
    public void LoadsBaseAndPatchPtcl()
    {
        Assert.Equal(22, Catalog.Base.VfxVersion);
        Assert.Equal(2264, Catalog.Base.EmitterSets.Count);
        Assert.Equal(8656, Catalog.Base.EmitterCount);
        Assert.NotNull(Catalog.Patch);
        Assert.Equal(53, Catalog.Patch!.EmitterSets.Count);
        Assert.Equal(244, Catalog.Patch.EmitterCount);

        output.WriteLine($"Loaded in {Catalog.LoadTime.TotalSeconds:F1}s; textures {Catalog.Base.Textures.Count}+{Catalog.Patch.Textures.Count}, " +
                         $"primitives {Catalog.Base.Primitives.Count}+{Catalog.Patch.Primitives.Count}, " +
                         $"shader variations {Catalog.Base.ShaderVariationCount}+{Catalog.Patch.ShaderVariationCount}");
        output.WriteLine($"Sets defined in both files: {Catalog.SetsInBothFiles.Count} {string.Join(", ", Catalog.SetsInBothFiles.Take(10))}");
    }

    [RomFsFact]
    public void ParsesEffectDataBase()
    {
        var db = Catalog.Database;
        Assert.Empty(db.Warnings);
        Assert.Equal(849, db.Actors.Count);
        Assert.NotEmpty(db.DrawCategories);

        var kuribo = db.Actors.Single(a => a.ActorName == "KuriboMini");
        var sink = kuribo.Effects.Single(e => e.Name == "Sink");
        Assert.Equal("GrowFlowerSeedSandSink", sink.Resources.Single().ResourceName);
        Assert.Equal("SandSurface", sink.JointName);
        Assert.Equal(40f, sink.PosOffset!.Value.Y);
        Assert.Contains("EmitTrans", sink.Flags);
        Assert.True(sink.Actions.Single().KeepEmitter);
        Assert.Equal(0.6f, kuribo.Effects.Single(e => e.Name == "Die").Scale!.Value, 3);

        var unresolved = Catalog.UnresolvedReferences.Select(u => u.Reference.ResourceName).Distinct().ToList();
        output.WriteLine($"{db.Actors.Sum(a => a.Effects.Count)} actor effects; {unresolved.Count} unresolved resource names: {string.Join(", ", unresolved.Take(15))}");
        Assert.NotEmpty(Catalog.GetUsages("CommonEnemyDie"));
    }

    [RomFsFact]
    public void EveryTextureReferenceResolves()
    {
        foreach (var resource in Catalog.Resources)
            foreach (var emitter in resource.EmitterSets.SelectMany(s => s.AllEmitters))
                foreach (var (slot, _, texture) in emitter.UsedSamplers())
                    Assert.True(texture != null, $"{emitter.Path} sampler {slot} has an unknown texture id");
    }

    [RomFsFact]
    public void AllTexturesDeswizzle()
    {
        int count = 0;
        foreach (var texture in Catalog.Resources.SelectMany(r => r.Textures))
        {
            Assert.True(texture.Format.IsSupported, $"{texture.Name}: {texture.Format.Name}");
            var decoded = TextureDecoder.Decode(texture);
            Assert.Equal(texture.MipCount * texture.LayerCount, decoded.Surfaces.Count);
            foreach (var s in decoded.Surfaces)
                Assert.Equal(texture.Format.WidthInElements(s.Width) * texture.Format.HeightInElements(s.Height) * texture.Format.BytesPerElement, s.Data.Length);
            count++;
        }
        output.WriteLine($"Decoded {count} textures.");
    }

    [RomFsFact]
    public void AllPrimitivesProduceValidMeshes()
    {
        foreach (var primitive in Catalog.Resources.SelectMany(r => r.Primitives))
        {
            var mesh = primitive.GetMesh();
            Assert.True(mesh.Positions.Length > 0, $"{primitive.Name} has no vertices");
            Assert.True(mesh.Indices.Length % 3 == 0, $"{primitive.Name} index count {mesh.Indices.Length}");
            Assert.All(mesh.Indices, i => Assert.True(i < mesh.Positions.Length, $"{primitive.Name}: index {i} out of range"));
        }

        int particleMeshes = Catalog.Resources.SelectMany(r => r.EmitterSets).SelectMany(s => s.AllEmitters).Count(e => e.ParticlePrimitive != null);
        output.WriteLine($"{particleMeshes} emitters use a primitive particle mesh.");
        Assert.True(particleMeshes > 0);
    }

    [RomFsFact]
    public void TranslatesShadersWithReflectionNames()
    {
        var emitter = Catalog.Base.FindEmitterSet("AirBubbleAppear")!.Emitters[0];
        var program = ShaderTranslator.TranslateCached(Catalog.Base, emitter.Data.ShaderReferences.ShaderIndex);

        var vs = program.GetStage(ShaderStageKind.Vertex)!;
        var fs = program.GetStage(ShaderStageKind.Fragment)!;
        Assert.Null(vs.Error);
        Assert.Null(fs.Error);
        Assert.Contains("sysEmitterStaticUniformBlock", vs.AnnotatedGlsl);
        Assert.Contains("sysLocalPosAttr", vs.AnnotatedGlsl);
        Assert.Contains(fs.Symbols, s => s.Kind == ReflectionKind.Sampler && s.Name == "sysTextureSampler0");
        foreach (var stage in program.Stages.Where(s => s.RawGlsl.Contains("_c1.data")))
            Assert.True(stage.Constants.Length >= 16, $"{stage.Stage} reads constant buffer 1 but no constants were extracted");
        output.WriteLine($"Variation {program.VariationIndex}: {program.TranslateTime.TotalMilliseconds:F0} ms, " +
                         $"VS symbols: {string.Join(", ", vs.Symbols.Select(s => s.Name))}");
    }

    [RomFsFact]
    public void ShaderCacheKeysFollowBytecode()
    {
        var variations = Enumerable.Range(0, Catalog.Base.ShaderVariationCount).Select(Catalog.Base.GetShaderVariation).ToList();
        var keys = variations.Select(v => ShaderBinaryCache.KeyOf(v)).ToList();
        Assert.All(keys, Assert.NotNull);
        Assert.Equal(keys, variations.Select(v => ShaderBinaryCache.KeyOf(v)));
        // Many variations are byte-identical programs; those share one cache entry.
        int distinct = keys.Distinct().Count();
        output.WriteLine($"{variations.Count} variations, {distinct} distinct programs");
        Assert.InRange(distinct, 1000, variations.Count);
    }

    [RomFsFact]
    public void PreparesGameShadersForCompilation()
    {
        var rng = new Random(11);
        int gbuffer = 0;
        var unnamed = new Dictionary<string, int>();
        for (int i = 0; i < 60; i++)
        {
            int index = rng.Next(Catalog.Base.ShaderVariationCount);
            var source = GameShaderSource.Create(ShaderTranslator.TranslateCached(Catalog.Base, index));

            Assert.Contains("layout (location = 0) out vec4 ops_Color;", source.Fragment);
            Assert.DoesNotContain(" out vec4 sysOutputColor0;", source.Fragment);
            Assert.Contains(source.Inputs, input => input.Name == "sysLocalPosAttr");
            // Negation is printed as a unary minus with correct precedence (TranslatorFixups), never "a * 0.0 - b".
            Assert.DoesNotMatch(@"[*/] 0(\.0)? - ", source.Vertex + source.Fragment);
            // Every uniform block and sampler binding is one of ours.
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(source.Vertex + source.Fragment, @"layout \(binding = (\d+), std140\) uniform _(\w+)"))
                Assert.True(int.Parse(m.Groups[1].Value) < GameShaderBindings.BlockCount, m.Value);
            // Unnamed constant buffers (no reflection entry) bind to the shared "unknown" slot; record whether the code reads them.
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(source.Vertex + source.Fragment, @"uniform _((?:vp|fp)_c(\d+))"))
            {
                if (m.Groups[2].Value == "1") continue;
                string name = m.Groups[1].Value;
                bool used = (source.Vertex + source.Fragment).Contains(name + ".data", StringComparison.Ordinal);
                unnamed[name + (used ? " (read)" : " (declared only)")] = unnamed.GetValueOrDefault(name + (used ? " (read)" : " (declared only)")) + 1;
            }
            if (source.WritesGBuffer) gbuffer++;
        }
        output.WriteLine($"{gbuffer}/60 sampled programs write the G-buffer");
        output.WriteLine("unnamed constant buffers: " + string.Join(", ", unnamed.Select(kv => $"{kv.Key} x{kv.Value}")));
        Assert.DoesNotContain(unnamed.Keys, k => k.EndsWith("(read)"));
    }

    [RomFsFact]
    public void TranslatesSampleOfShaderVariations()
    {
        var rng = new Random(7);
        var failures = new List<string>();
        for (int i = 0; i < 40; i++)
        {
            int index = rng.Next(Catalog.Base.ShaderVariationCount);
            var program = ShaderTranslator.TranslateCached(Catalog.Base, index);
            failures.AddRange(program.Stages.Where(s => s.Error != null).Select(s => $"{index}/{s.Stage}: {s.Error}"));
        }
        for (int i = 0; i < 5; i++)
        {
            int index = rng.Next(Catalog.Base.ComputeShaderVariationCount);
            var program = ShaderTranslator.TranslateCached(Catalog.Base, index, compute: true);
            Assert.Single(program.Stages);
            failures.AddRange(program.Stages.Where(s => s.Error != null).Select(s => $"compute {index}: {s.Error}"));
        }
        Assert.Empty(failures);
    }
}
