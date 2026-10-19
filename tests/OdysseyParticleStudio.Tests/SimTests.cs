using System.Numerics;
using EffectLibrary.EFT2;
using OdysseyParticleStudio.Sim;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Vfx;
using Xunit;
using Xunit.Abstractions;

namespace OdysseyParticleStudio.Tests;

public class CurveTests
{
    private static AnimationKeyTable Table(params (float T, float V)[] keys)
    {
        var table = new AnimationKeyTable();
        for (int i = 0; i < table.Keys.Length; i++)
            table.Keys[i] = i < keys.Length ? new AnimationKey { Time = keys[i].T, X = keys[i].V, Y = keys[i].V, Z = keys[i].V } : new AnimationKey();
        return table;
    }

    [Theory]
    [InlineData(-1f, 0f)]
    [InlineData(0f, 0f)]
    [InlineData(0.25f, 0.5f)]
    [InlineData(0.5f, 1f)]
    [InlineData(0.75f, 0.5f)]
    [InlineData(2f, 0f)]
    public void KeyTableInterpolatesAndClamps(float t, float expected)
    {
        var table = Table((0, 0), (0.5f, 1), (1, 0));
        Assert.Equal(expected, KeyTable.Sample(table, 3, t).X, 5);
    }

    [Fact]
    public void KeyTableIgnoresKeysBeyondCount()
    {
        var table = Table((0, 2), (1, 10));
        Assert.Equal(2f, KeyTable.Sample(table, 1, 0.9f).X);
    }

    [Fact]
    public void AnimationTimeLoopsWithRate()
    {
        Assert.Equal(0.5f, KeyTable.AnimationTime(age: 15, life: 100, loopRate: 10, loopRandom: 0, random: 0), 5);
        Assert.Equal(0.25f, KeyTable.AnimationTime(age: 25, life: 100, loopRate: 0, loopRandom: 0, random: 0.9f), 5);
        // A random phase offset of 0.5 loops shifts a half period.
        Assert.Equal(0.0f, KeyTable.AnimationTime(age: 15, life: 100, loopRate: 10, loopRandom: 1, random: 0.5f), 5);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.95f)]
    [InlineData(0.8f)]
    public void ClosedFormVelocityMatchesFrameStepping(float air)
    {
        // pos += vel; vel *= air (per frame) == vel0 · Σ air^k
        var vel = new Vector3(3, 1, -2);
        var pos = Vector3.Zero;
        for (int frame = 0; frame < 40; frame++)
        {
            Assert.True(Vector3.Distance(pos, Motion.Displacement(new Vector3(3, 1, -2), Vector3.Zero, air, frame)) < 1e-3f);
            pos += vel;
            vel *= air;
        }
    }

    [Fact]
    public void GravityWithoutAirResistanceIsQuadratic() =>
        Assert.Equal(new Vector3(0, -50, 0), Motion.Displacement(Vector3.Zero, new Vector3(0, -1, 0), 1f, 10));

    [Fact]
    public void GravityIntegralIsContinuousAtNoResistance() =>
        Assert.Equal(Motion.GravityIntegral(1f, 30), Motion.GravityIntegral(0.99999f, 30), 1);

    [Fact]
    public void RandomIsDeterministicAndInRange()
    {
        var a = new SimRandom(42);
        var b = new SimRandom(42);
        for (int i = 0; i < 1000; i++)
        {
            float x = a.NextFloat();
            Assert.Equal(x, b.NextFloat());
            Assert.InRange(x, 0f, 0.99999994f);
        }
        Assert.InRange(new SimRandom(7).NextUnitVector().Length(), 0.999f, 1.001f);
    }

    [Fact]
    public void BuildsRuntimeFlagsFromEmitterSettings()
    {
        var data = new EmitterData
        {
            ParticleFluctuation = new ParticleFlucInfo { IsWaveType = 16 },
            ParticleData = new ParticleData { RotRevRandZ = true },
            TextureAnim0 = new TextureAnim { PatternAnimType = 3, IsPatAnimLoopRandom = 1 },
            TextureAnim1 = new TextureAnim { PatternAnimType = 1, InvRandV = 1 },
            TextureAnim2 = new TextureAnim(),
        };
        // saw wave | tex0 loop | tex1 fit-to-life | Z rotation random | tex1 V inversion | tex0 loop-random start
        Assert.Equal(0x2u | 0x40u | 0x100u | 0x40000u | 0x400000u | 0x2000000u, GameUniforms.RuntimeFlags(data));
    }

    [Fact]
    public void PadsUnusedKeysWithLastKeyAtIncreasingTimes()
    {
        var table = new AnimationKeyTable();
        for (int i = 0; i < 8; i++)
            table.Keys[i] = new AnimationKey();
        (table.Keys[0].X, table.Keys[0].Time) = (1, 0);
        (table.Keys[1].X, table.Keys[1].Time) = (0.5f, 0.75f);
        (table.Keys[2].X, table.Keys[2].Time) = (0, 0.75f);

        GameUniforms.PadKeys(table, 3);

        Assert.Equal([1f, 0.5f, 0f, 0f, 0f, 0f, 0f, 0f], table.Keys.Select(k => k.X));
        for (int i = 1; i < 8; i++)
            Assert.True(table.Keys[i].Time > table.Keys[i - 1].Time, $"key {i} time must increase");
        Assert.Equal(0.75f, table.Keys[1].Time);
    }
}

public class TexturingTests
{
    private static TexPatAnim Pattern(float num, float frequency, params int[] table)
    {
        var p = new TexPatAnim { Num = num, Frequency = frequency, Table = new int[32] };
        table.CopyTo(p.Table, 0);
        return p;
    }

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(3.9f, 0)]
    [InlineData(4f, 1)]
    [InlineData(31f, 7)]
    [InlineData(32f, 0)]
    public void LoopingPatternAdvancesEveryFrequencyFrames(float age, int expected) =>
        Assert.Equal(expected, ParticleTexturing.PatternCell(ParticleTexturing.PatternMode.Loop, Pattern(8, 4), false, age, 100, 0));

    [Fact]
    public void ClampPatternHoldsLastCell() =>
        Assert.Equal(3, ParticleTexturing.PatternCell(ParticleTexturing.PatternMode.Clamp, Pattern(4, 2), false, 50, 100, 0));

    [Fact]
    public void FitLifePatternSpansTheParticleLife()
    {
        var pattern = Pattern(10, 1);
        Assert.Equal(0, ParticleTexturing.PatternCell(ParticleTexturing.PatternMode.FitLife, pattern, false, 0, 50, 0));
        Assert.Equal(5, ParticleTexturing.PatternCell(ParticleTexturing.PatternMode.FitLife, pattern, false, 25, 50, 0));
        Assert.Equal(9, ParticleTexturing.PatternCell(ParticleTexturing.PatternMode.FitLife, pattern, false, 49.9f, 50, 0));
    }

    [Fact]
    public void PatternTableRemapsSteps() =>
        Assert.Equal(14, ParticleTexturing.PatternCell(ParticleTexturing.PatternMode.Loop, Pattern(4, 1, 12, 13, 14, 15), false, 2, 100, 0));

    [Fact]
    public void IdentityTransformMapsCornersToUnitSquare()
    {
        Assert.Equal(new Vector2(0, 0), UvTransform.Identity.Apply(new Vector2(-0.5f, 0.5f)));
        Assert.Equal(new Vector2(1, 1), UvTransform.Identity.Apply(new Vector2(0.5f, -0.5f)));
    }
}

public class SimulationTests(CatalogFixture fixture, ITestOutputHelper output) : IClassFixture<CatalogFixture>
{
    private EffectCatalog Catalog => fixture.Catalog;

    private EmitterNode Emitter(string path) =>
        Catalog.Base.EmitterSets.SelectMany(s => s.AllEmitters).First(e => e.Path == path);

    [RomFsFact]
    public void OneTimeBurstEmitsOnceAtStart()
    {
        var node = Catalog.Base.EmitterSets.SelectMany(s => s.Emitters)
            .First(e => e.Data.Emission.isOneTime && e.Data.Emission.Duration == 1 && e.Data.Emission.Rate >= 2 && e.Data.Emission.Start > 0);
        var sim = new EmitterSimulation(new EmitterDefinition(node), 0, new SimulationSettings());
        sim.Schedule.EnsureUntil(1000);

        var evt = Assert.Single(sim.Schedule.Events);
        Assert.Equal(node.Data.Emission.Start, (uint)evt.Frame);
        Assert.Equal((int)MathF.Round(node.Data.Emission.Rate), evt.Count);
        Assert.True(sim.Schedule.IsExhausted);
    }

    [RomFsFact]
    public void ContinuousEmissionFollowsRateAndInterval()
    {
        var node = Catalog.Base.EmitterSets.SelectMany(s => s.Emitters).First(e =>
            !e.Data.Emission.isOneTime && e.Data.Emission.Interval == 4 && e.Data.Emission.Rate == 1
            && BitConverter.SingleToInt32Bits(e.Data.Emission.IntervalRandom) == 0 && !e.SubSections.Any(s => s.Magic == "EATR"));
        var def = new EmitterDefinition(node);
        var sim = new EmitterSimulation(def, 0, new SimulationSettings());

        // One particle every 5 frames from the start frame.
        int emitted = sim.Schedule.EmittedBy(def.StartFrame + 99);
        Assert.Equal(20, emitted);
        Assert.Null(sim.EndFrame);
    }

    [RomFsFact]
    public void EvaluationIsIndependentOfHistory()
    {
        var set = Catalog.Base.FindEmitterSet("AirBubbleGet")!;
        var a = new EffectSimulation(set, new SimulationSettings { Seed = 9 });
        var b = new EffectSimulation(set, new SimulationSettings { Seed = 9 });
        var fromScratch = new List<SimParticle>();
        var afterScrub = new List<SimParticle>();

        b.Evaluate(60, afterScrub); // touch a later frame first
        a.Evaluate(12, fromScratch);
        b.Evaluate(12, afterScrub);

        Assert.NotEmpty(fromScratch);
        Assert.Equal(fromScratch.Count, afterScrub.Count);
        for (int i = 0; i < fromScratch.Count; i++)
            Assert.Equal(fromScratch[i].Position, afterScrub[i].Position);
    }

    [RomFsFact]
    public void ChildEmitterEmitsFromItsParentParticlesLateInTheirLife()
    {
        // AirBubbleGet/BubbleBig/BubbleChild: a one-shot burst at 95% of each bubble's life (80±50 frames).
        var set = Catalog.Base.FindEmitterSet("AirBubbleGet")!;
        var sim = new EffectSimulation(set, new SimulationSettings { Seed = 3 });
        var child = Assert.IsType<ChildEmitterSimulation>(sim.Emitters.Single(e => e.Definition.Name == "BubbleChild"));
        int parentIndex = child.Parent.Index;
        var particles = new List<SimParticle>();

        sim.Evaluate(25, particles); // before 95% of the shortest possible parent life
        Assert.DoesNotContain(particles, p => p.Emitter == child.Index);

        int checkedBursts = 0;
        for (int frame = 26; frame < 140 && checkedBursts < 3; frame++)
        {
            sim.Evaluate(frame, particles);
            var born = particles.Where(p => p.Emitter == child.Index && p.Age < 1).ToList();
            if (born.Count == 0)
                continue;
            var parents = particles.Where(p => p.Emitter == parentIndex).Select(p => p.Position).ToList();
            foreach (var p in born)
            {
                Assert.Equal(frame, p.Spawn.Birth, 3); // births are in effect frames
                Assert.Contains(parents, q => Vector3.Distance(q, p.EmitterTransform.Translation) < 1e-3f);
            }
            checkedBursts++;
        }
        Assert.True(checkedBursts > 0, "no child bursts");
    }

    [RomFsFact]
    public void ChildEmittersAreIndependentOfHistory()
    {
        var set = Catalog.Base.FindEmitterSet("EffectObjFireworksCityWorld")!;
        var fresh = new List<SimParticle>();
        var scrubbed = new List<SimParticle>();
        var b = new EffectSimulation(set, new SimulationSettings { Seed = 4 });
        b.Evaluate(90, scrubbed);
        b.Evaluate(30, scrubbed);
        new EffectSimulation(set, new SimulationSettings { Seed = 4 }).Evaluate(30, fresh);

        Assert.Contains(fresh, p => b.Emitters[p.Emitter] is ChildEmitterSimulation);
        Assert.Equal(fresh.Select(p => (p.Emitter, p.Position)), scrubbed.Select(p => (p.Emitter, p.Position)));
    }

    [RomFsFact]
    public void DifferentSeedsGiveDifferentParticles()
    {
        var set = Catalog.Base.FindEmitterSet("AirBubbleGet")!;
        var p1 = new List<SimParticle>();
        var p2 = new List<SimParticle>();
        new EffectSimulation(set, new SimulationSettings { Seed = 1 }).Evaluate(10, p1);
        new EffectSimulation(set, new SimulationSettings { Seed = 2 }).Evaluate(10, p2);
        Assert.Equal(p1.Count, p2.Count);
        Assert.NotEqual(p1.Select(p => p.Position), p2.Select(p => p.Position));
    }

    [RomFsFact]
    public void ParticlesDieAfterTheirLife()
    {
        var node = Emitter("AirBubbleGet/BubbleBig");
        var def = new EmitterDefinition(node);
        var sim = new EmitterSimulation(def, 0, new SimulationSettings());
        var particles = new List<SimParticle>();

        sim.Evaluate(def.StartFrame + 1, particles);
        Assert.NotEmpty(particles);
        Assert.All(particles, p => Assert.True(p.Life <= def.Life && p.Life >= def.Life * (1 - def.LifeRandom) - 1));

        particles.Clear();
        sim.Evaluate(def.StartFrame + def.Life + 1, particles);
        Assert.Empty(particles);
        Assert.Equal(def.StartFrame + 1 + def.Life, sim.EndFrame);
    }

    [RomFsFact]
    public void SphereVolumeEmitsOnItsSurface()
    {
        var node = Catalog.Base.EmitterSets.SelectMany(s => s.Emitters).First(e =>
            e.Data.ShapeInfo.VolumeType == (byte)VolumeShape.Sphere && e.Data.ShapeInfo.SweepLatitude >= MathF.PI - 1e-3f
            && e.Data.ShapeInfo.VolumeRadiusX > 1 && e.Data.ShapeInfo.VolumeRadiusX == e.Data.ShapeInfo.VolumeRadiusY && e.Data.ShapeInfo.VolumeRadiusY == e.Data.ShapeInfo.VolumeRadiusZ
            && e.Data.Emission.PositionRandom == 0 && e.Data.EmitterInfo.TransRandX == 0
            && e.Data.ShapeInfo.VolumeFormScaleX == 1 && e.SubSections.All(s => s.Magic is not ("EASS" or "EAET")));
        var def = new EmitterDefinition(node);
        var sim = new EmitterSimulation(def, 0, new SimulationSettings());
        var center = sim.StateAt(def.StartFrame).Transform.Translation;
        float radius = def.VolumeRadius.X * def.EmitterScale.X;

        var particles = new List<SimParticle>();
        sim.Evaluate(def.StartFrame, particles); // age 0: still at the emission position
        Assert.NotEmpty(particles);
        Assert.All(particles, p => Assert.InRange(Vector3.Distance(p.Position, center), radius * 0.999f, radius * 1.001f));
    }

    [RomFsFact]
    public void DividedSphereUsesItsDirectionTable()
    {
        var node = Emitter("BombTailBombExplosion/SpreadSparkNew");
        var def = new EmitterDefinition(node);
        Assert.Equal(VolumeShape.SphereDiv64, def.Shape);
        Assert.Equal(node.Data.ShapeInfo.VolumeTblIndex64, (byte)def.DivideCount);

        var sim = new EmitterSimulation(def, 0, new SimulationSettings());
        var center = sim.StateAt(def.StartFrame).Transform.Translation;
        var particles = new List<SimParticle>();
        sim.Evaluate(def.StartFrame, particles);
        var directions = particles.Select(p => Vector3.Normalize(p.Position - center)).ToList();
        Assert.True(directions.Count > 1);
        Assert.Contains(directions, d => Vector3.Dot(d, directions[0]) < 0.99f);
    }

    [RomFsFact]
    public void FlipbookEmitterSelectsCellsWithinItsAtlas()
    {
        var node = Catalog.Base.EmitterSets.SelectMany(s => s.Emitters).First(e =>
            e.Data.TextureAnim0.PatternAnimType == 3 && e.Data.EmitterStatic.TexScrollAnim0.UVDivX == 8 && e.Data.EmitterStatic.TexScrollAnim0.UVDivY == 4);
        var def = new EmitterDefinition(node);
        var sim = new EmitterSimulation(def, 0, new SimulationSettings());
        var particles = new List<SimParticle>();
        sim.Evaluate(def.StartFrame + 20, particles);
        Assert.NotEmpty(particles);
        foreach (var p in particles)
        {
            var uv = ParticleTexturing.Evaluate(def, p, 0);
            // One cell of an 8x4 atlas is 1/8 x 1/4 of the texture; its centre lies inside [0, 1].
            Assert.Equal(1f / 8, MathF.Abs(uv.A.X) - (def.Data.EmitterStatic.TexScrollAnim0.ScaleX - 1), 3);
            var center = uv.Apply(Vector2.Zero);
            Assert.InRange(center.X + def.Data.EmitterStatic.TexScrollAnim0.ScrollX, 0f, 1f);
        }
    }

    [RomFsFact]
    public void StaticBlockIsTheEmitterBinaryWithRuntimeFields()
    {
        var node = Emitter("AirBubbleGet/BubbleBig");
        var block = GameUniforms.EmitterStatic(node);
        Assert.Equal(node.Emitter.BinaryData.Length, block.Length);

        // data[5] (byte 80) starts EmitterStatic: Flags1 gains the runtime feature bits, the other flags are as stored.
        Assert.Equal(BitConverter.ToUInt32(node.Emitter.BinaryData, 80) | GameUniforms.RuntimeFlags(node.Data), BitConverter.ToUInt32(block, 80));
        Assert.Equal(node.Emitter.BinaryData.AsSpan(84, 12).ToArray(), block.AsSpan(84, 12).ToArray());
        // data[48] holds TexScrollAnim0's UVScale/UVDiv (UVScale filled in).
        Assert.Equal(0f, BitConverter.ToSingle(node.Emitter.BinaryData, 48 * 16));
        Assert.Equal(1f, BitConverter.ToSingle(block, 48 * 16));
        Assert.Equal(node.Data.EmitterStatic.TexScrollAnim0.UVDivX, BitConverter.ToSingle(block, 48 * 16 + 8));
        // data[59].x is ColorScale and data[11] gravity, read straight from the binary.
        Assert.Equal(node.Data.EmitterStatic.ColorScale, BitConverter.ToSingle(block, 59 * 16));
        Assert.Equal(node.Data.EmitterStatic.GravityScale, BitConverter.ToSingle(block, 11 * 16 + 12));
    }

    [RomFsFact]
    public void EmitterScaleAnimationScalesMeshParticlesOnEveryAxis()
    {
        // KuriboRun's smoke is a ~120-unit mesh with base scale 60; its EASL animation (≈0.3–0.45) sets the real size.
        var set = Emitter("KuriboRun/Smoke").Set;
        var particles = new List<SimParticle>();
        new EffectSimulation(set).Evaluate(10, particles);
        Assert.NotEmpty(particles);
        Assert.All(particles, p => Assert.InRange(MathF.Abs(p.Scale.Z), 0, 5));
    }

    [RomFsFact]
    public void EveryEmitterSimulatesWithoutErrors()
    {
        var particles = new List<SimParticle>();
        int emitters = 0, withParticles = 0, maxAlive = 0, limited = 0;
        foreach (var resource in Catalog.Resources)
        {
            foreach (var set in resource.EmitterSets)
            {
                var sim = new EffectSimulation(set);
                foreach (float frame in new[] { 0f, 15f, 60f, 240f })
                {
                    sim.Evaluate(frame, particles);
                    maxAlive = Math.Max(maxAlive, particles.Count);
                    foreach (var p in particles)
                    {
                        Assert.True(float.IsFinite(p.Position.X) && float.IsFinite(p.Position.Y) && float.IsFinite(p.Position.Z), $"{set.Name}: NaN position");
                        Assert.True(float.IsFinite(p.Color0.X) && float.IsFinite(p.Scale.X), $"{set.Name}: NaN appearance");
                    }
                }
                foreach (var e in sim.Emitters)
                {
                    emitters++;
                    if (e.EmittedBy(240) > 0) withParticles++;
                    if (e.Definition.Limitations.Count > 0) limited++;
                }
            }
        }
        output.WriteLine($"{emitters} emitters simulated; {withParticles} emitted by frame 240; max alive in one set {maxAlive}; {limited} have unsupported features");
        Assert.True(withParticles > emitters * 0.8);
    }
}
