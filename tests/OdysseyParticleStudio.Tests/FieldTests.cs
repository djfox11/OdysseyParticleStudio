using System.Buffers.Binary;
using System.Numerics;
using OdysseyParticleStudio.Sim;
using OdysseyParticleStudio.Smo;
using Xunit;

namespace OdysseyParticleStudio.Tests;

public class FieldTests
{
    /// <summary>A field payload in the layouts SMO uses; <paramref name="words"/> are (offset, value) pairs.</summary>
    private static byte[] Payload(int size, params (int Offset, object Value)[] words)
    {
        var data = new byte[size];
        foreach (var (o, v) in words)
        {
            if (v is float f) BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(o), f);
            else BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(o), (int)v);
        }
        return data;
    }

    private static Vector3 Run(ParticleField field, Vector3 start, int frames, Vector3 baseVelocity = default)
    {
        var p = new FieldParticle();
        for (int i = 0; i < frames; i++)
        {
            p.BasePosition = start + baseVelocity * i;
            p.BaseVelocity = baseVelocity;
            field.Step(ref p, new FieldFrame(i, 100, 7, Matrix4x4.Identity));
            p.Offset += p.Velocity;
        }
        return start + baseVelocity * frames + p.Offset;
    }

    [Fact]
    public void SpinRotatesAboutItsAxisKeepingTheRadius()
    {
        // FSPN: 0.1 rad/frame about Y, no outward push; the curve at +0x18 has one key, so it doesn't apply.
        var spin = ParticleField.Parse("FSPN", Payload(308, (0x0, 0.1f), (0x4, 1), (0x18, 1), (0x1C, 100)))!;
        var end = Run(spin, new Vector3(10, 5, 0), 10);
        Assert.Equal(10, new Vector2(end.X, end.Z).Length(), 3);
        Assert.Equal(5, end.Y, 4);
        Assert.Equal(1f, MathF.Atan2(-end.Z, end.X), 3);
    }

    [Fact]
    public void ConvergenceApproachesItsPoint()
    {
        var field = ParticleField.Parse("FCOV", Payload(168, (0x4, 0f), (0x8, 50f), (0xC, 0f), (0x10, 0.1f), (0x20, 1), (0x24, 100)))!;
        var end = Run(field, new Vector3(100, 0, 0), 30);
        Assert.InRange(Vector3.Distance(end, new Vector3(0, 50, 0)), 0, Vector3.Distance(new Vector3(100, 0, 0), new Vector3(0, 50, 0)) * 0.05f);
    }

    [Fact]
    public void CollisionBouncesOffItsPlaneThenRests()
    {
        // FCOL: plane at y = 0, restitution 0.5, two bounces. The base motion falls under gravity.
        var field = ParticleField.Parse("FCOL", Payload(20, (0x0, 0), (0x4, 0f), (0x8, 0.5f), (0xC, 2)))!;
        var p = new FieldParticle();
        static Vector3 Base(int i) => new(0, 20 - 0.25f * i * i, 0);
        float lowest = float.MaxValue;
        for (int i = 0; i < 60; i++)
        {
            p.BasePosition = Base(i);
            p.BaseVelocity = Base(i + 1) - Base(i);
            field.Step(ref p, new FieldFrame(i, 100, 7, Matrix4x4.Identity));
            lowest = MathF.Min(lowest, p.Position.Y);
            p.Offset += p.Velocity;
        }
        Assert.True(lowest >= -1e-3f, $"went through the plane: {lowest}");
        Assert.True(p.Bounces > 2, $"{p.Bounces} contacts"); // two bounces, then resting contacts
        Assert.InRange(Base(60).Y + p.Offset.Y, -1f, 0.01f); // resting: at most one frame of gravity below the plane before the next lift
    }

    [Fact]
    public void CollisionCanKill()
    {
        var field = ParticleField.Parse("FCOL", Payload(20, (0x0, 1), (0x4, 0f), (0x8, 0.5f), (0xC, -1)))!;
        var p = new FieldParticle { BasePosition = new Vector3(0, -1, 0) };
        field.Step(ref p, new FieldFrame(0, 100, 7, Matrix4x4.Identity));
        Assert.True(p.Dead);
    }

    [Fact]
    public void StrengthCurveNeedsTwoKeys()
    {
        // FPAD adds (1, 0, 0) per frame; a 2-key curve fades it from 1 to 0 over the life.
        var constant = ParticleField.Parse("FPAD", Payload(164, (0x4, 1f), (0x1C, 1), (0x20, 100)))!;
        var faded = ParticleField.Parse("FPAD", Payload(164, (0x4, 1f), (0x1C, 2), (0x20, 100),
            (0x24, 1f), (0x30, 0f), (0x34, 0f), (0x40, 1f)))!;
        Assert.Equal(100, Run(constant, Vector3.Zero, 100).X, 3);
        Assert.Equal(50, Run(faded, Vector3.Zero, 100).X, 0);
    }

    [Fact]
    public void CurlNoiseIsDivergenceFree()
    {
        var p = new Vector3(1.3f, -0.7f, 2.1f);
        const float e = 0.05f;
        float div = (CurlAt(p + new Vector3(e, 0, 0)).X - CurlAt(p - new Vector3(e, 0, 0)).X
                   + CurlAt(p + new Vector3(0, e, 0)).Y - CurlAt(p - new Vector3(0, e, 0)).Y
                   + CurlAt(p + new Vector3(0, 0, e)).Z - CurlAt(p - new Vector3(0, 0, e)).Z) / (2 * e);
        Assert.True(MathF.Abs(div) < 0.2f * CurlAt(p).Length() + 0.05f, $"divergence {div}");

        static Vector3 CurlAt(Vector3 x)
        {
            // Through the field: power 1, scale 0.1 (frequency 1), no scroll.
            var field = ParticleField.Parse("FCLN", Payload(36, (0x10, 1f), (0x14, 1f), (0x18, 1f), (0x1C, 0.1f)))!;
            var particle = new FieldParticle { BasePosition = x };
            field.Step(ref particle, new FieldFrame(0, 100, 7, Matrix4x4.Identity));
            return particle.Offset;
        }
    }
}

public class FieldSimulationTests(CatalogFixture fixture) : IClassFixture<CatalogFixture>
{
    [RomFsFact]
    public void FieldsParseForEverythingButOneUnknownType()
    {
        var unparsed = fixture.Catalog.Resources.SelectMany(r => r.EmitterSets).SelectMany(s => s.AllEmitters)
            .SelectMany(e => e.SubSections.Where(x => x.Description.Category == Vfx.SectionCategory.Field))
            .Where(x => ParticleField.Parse(x.Magic, x.Section.Data) == null)
            .Select(x => x.Magic).Distinct().ToList();
        Assert.Equal(["FCSF"], unparsed);
    }

    [RomFsFact]
    public void FieldedEmittersAreIndependentOfHistory()
    {
        // AirCurrentBlow/WindDust spins (FSPN); jumping ahead and back must match a fresh evaluation.
        var set = fixture.Catalog.Base.FindEmitterSet("AirCurrentBlow")!;
        var scrubbed = new List<SimParticle>();
        var fresh = new List<SimParticle>();
        var a = new EffectSimulation(set, new SimulationSettings { Seed = 5 });
        a.Evaluate(150, scrubbed);
        a.Evaluate(40.5f, scrubbed);
        a.Evaluate(41.5f, scrubbed);
        new EffectSimulation(set, new SimulationSettings { Seed = 5 }).Evaluate(41.5f, fresh);

        Assert.Contains(fresh, p => a.Emitters[p.Emitter].Definition.Fields.Count > 0);
        Assert.Equal(fresh.Select(p => p.Position), scrubbed.Select(p => p.Position));
    }
}

public class PluginTests
{
    [Fact]
    public void AreaLoopWrapsIntoItsBoxAndFadesAtTheFaces()
    {
        var loop = new AreaLoop(new Vector3(0, 50, 0), new Vector3(100, 200, 100), Vector3.Zero);
        var center = new Vector3(10, 0, 0);
        var (p, alpha) = loop.Wrap(new Vector3(10 + 130, 0, -260), center);
        Assert.Equal(10 + 30, p.X, 3);
        Assert.Equal(40, p.Z, 3);
        Assert.Equal(1, alpha, 3);
        // 90 of 100 units from the centre to the top face: 10 from it, within the 50-unit fade.
        Assert.Equal(0.2f, loop.Wrap(new Vector3(10, 90, 0), center).Alpha, 3);
    }

    [Fact]
    public void AreaLoopPluginBlockMatchesTheShaderLayout()
    {
        var loop = new AreaLoop(new Vector3(25, 0, 0), new Vector3(100, 200, 300), Vector3.Zero);
        var d = GameUniforms.AreaLoopPlugin(loop, new Vector3(1, 2, 3));
        Assert.Equal([50f, 100f, 150f], d[44..47]);  // half size
        Assert.Equal([-1f, -2f, -3f], d[36..39]);    // world → area translation
        Assert.Equal([1f, 2f, 3f], d[20..23]);       // area → world translation
        Assert.Equal(0.5f, d[4]);                    // fade 25 over half-size 50
    }

    private static SimParticle Particle(int index, float birth, float age, Vector3 position) => new()
    {
        Index = index, Age = age, Position = position, Scale = new Vector3(2), Spawn = new ParticleSpawn { Index = index, Birth = birth },
    };

    [Fact]
    public void HistoryStripeTrailsThePathNewestFirst()
    {
        var settings = new StripeSettings(StripeKind.History, 4, 0, 1, 1, 1, 1);
        var head = Particle(0, 0, 10, new Vector3(0, 10, 0));
        var stripes = StripeBuilder.Build(settings, [head], 10,
            (p, frame) => p with { Position = new Vector3(0, frame, 0) }, Matrix4x4.Identity);

        var stripe = Assert.Single(stripes);
        Assert.Equal(4, stripe.Points);
        Assert.Equal(3 * 6, stripe.Vertices.Length);
        Assert.Equal(new Vector4(0, 10, 0, 2), stripe.Vertices[0].Attr0);   // head, one side
        Assert.Equal(new Vector4(0, 10, 0, -2), stripe.Vertices[1].Attr0);  // head, other side
        Assert.Equal(7, stripe.Vertices[^1].Attr0.Y);                         // three frames back
        Assert.Equal(1, stripe.Vertices[^1].Attr1.W);                         // U at the tail
        Assert.Equal(Vector3.UnitY, new Vector3(stripe.Vertices[0].Attr1.X, stripe.Vertices[0].Attr1.Y, stripe.Vertices[0].Attr1.Z));
    }

    [Fact]
    public void HistoryStopsAtBirth()
    {
        var settings = new StripeSettings(StripeKind.SuperHistory, 40, 0, 1, 1, 1, 0);
        var young = Particle(0, 8, 2, new Vector3(0, 10, 0));
        var stripe = Assert.Single(StripeBuilder.Build(settings, [young], 10,
            (p, frame) => p with { Position = new Vector3(0, frame, 0) }, Matrix4x4.Identity));
        Assert.Equal(3, stripe.Points); // ages 2, 1, 0
        Assert.Equal(2, stripe.Vertices[^1].Attr1.W); // EP03 passes the point index
    }

    [Fact]
    public void ConnectionStripeJoinsParticlesOldestFirst()
    {
        var settings = new StripeSettings(StripeKind.Connection, 0, 0, 1, 1, 1, 1);
        var particles = new[] { Particle(2, 5, 1, new Vector3(2, 0, 0)), Particle(0, 1, 5, new Vector3(0, 0, 0)), Particle(1, 3, 3, new Vector3(1, 0, 0)) };
        var stripe = Assert.Single(StripeBuilder.Build(settings, particles, 6, (_, _) => null, Matrix4x4.Identity));
        Assert.Equal(3, stripe.Points);
        Assert.Equal(0, stripe.Vertices[0].Attr0.X);
        Assert.Equal(2, stripe.Vertices[^1].Attr0.X);
        Assert.Equal(2, stripe.Head.Index);
    }
}

public class PluginCatalogTests(CatalogFixture fixture) : IClassFixture<CatalogFixture>
{
    [RomFsFact]
    public void EveryStripeAndAreaLoopPluginParses()
    {
        var emitters = fixture.Catalog.Resources.SelectMany(r => r.EmitterSets).SelectMany(s => s.AllEmitters).ToList();
        var stripes = emitters.Count(e => e.SubSections.Any(x => x.Magic is "EP01" or "EP02" or "EP03"));
        var loops = emitters.Count(e => e.SubSections.Any(x => x.Magic == "EP04"));
        var definitions = emitters.Where(e => e.SubSections.Any(x => x.Magic.StartsWith("EP0"))).Select(e => new EmitterDefinition(e)).ToList();
        Assert.Equal(stripes, definitions.Count(d => d.Stripe != null));
        Assert.Equal(loops, definitions.Count(d => d.AreaLoop != null));
        Assert.DoesNotContain(definitions, d => d.Limitations.Any(l => l.Contains("Plugin")));
    }
}
