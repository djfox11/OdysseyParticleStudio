using System.Numerics;
using OdysseyParticleStudio.Models;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Smo.Actors;
using Xunit;
using Xunit.Abstractions;

namespace OdysseyParticleStudio.Tests;

public class AnimationMathTests
{
    private static AnimationCurve Curve(CurveInterpolation interpolation, float[] frames, params float[] coefficients) => new()
    {
        Target = 0,
        Interpolation = interpolation,
        Frames = frames,
        Coefficients = coefficients,
    };

    [Fact]
    public void EvaluatesCubicSegmentsAndHoldsEnds()
    {
        // Segment 0 → 10: 1 + 2t + 3t² − t³ (ends at 5); key at 10 holds 5.
        var curve = Curve(CurveInterpolation.Cubic, [0, 10], 1, 2, 3, -1, 5, 0, 0, 0);
        Assert.Equal(1, curve.Evaluate(-5));
        Assert.Equal(1 + 2 * 0.5f + 3 * 0.25f - 0.125f, curve.Evaluate(5), 4);
        Assert.Equal(5, curve.Evaluate(10));
        Assert.Equal(5, curve.Evaluate(99));
    }

    [Fact]
    public void EvaluatesLinearAndStepCurves()
    {
        var linear = Curve(CurveInterpolation.Linear, [0, 4, 8], 0, 8, 0, 0, 8, -8, 0, 0, 0, 0, 0, 0);
        Assert.Equal(4, linear.Evaluate(2), 4);
        Assert.Equal(4, linear.Evaluate(6), 4);
        var step = Curve(CurveInterpolation.Step, [0, 3], 1, 0, 0, 0, 0, 0, 0, 0);
        Assert.Equal(1, step.Evaluate(2.9f));
        Assert.Equal(0, step.Evaluate(3));
    }

    [Fact]
    public void EulerXyzAppliesXThenYThenZ()
    {
        var q = BoneTransform.FromEulerXyz(new Vector3(MathF.PI / 2, 0, MathF.PI / 2));
        // +Y rotated 90° about X goes to +Z; then 90° about Z leaves +Z unchanged.
        var v = Vector3.Transform(Vector3.UnitY, q);
        Assert.True(Vector3.Distance(v, Vector3.UnitZ) < 1e-5f, v.ToString());
        // +X: unchanged by X, then 90° about Z goes to +Y.
        var x = Vector3.Transform(Vector3.UnitX, q);
        Assert.True(Vector3.Distance(x, Vector3.UnitY) < 1e-5f, x.ToString());
    }

    [Fact]
    public void BindPoseSkinsToIdentityAndChildrenFollowParents()
    {
        var rootBind = new BoneTransform { Scale = Vector3.One, Rotation = Quaternion.Identity, Translation = new Vector3(0, 10, 0) };
        var childBind = new BoneTransform { Scale = Vector3.One, Rotation = Quaternion.Identity, Translation = new Vector3(5, 0, 0) };
        var skeleton = new SkeletonData([new BoneData(0, "Root", -1, rootBind, true), new BoneData(1, "Child", 0, childBind, true)]);
        var pose = new Pose(skeleton);

        Assert.Equal(new Vector3(5, 10, 0), pose.World[1].Translation);
        Assert.True(pose.Skinning[1].IsIdentity || Matrix4x4.Decompose(pose.Skinning[1], out _, out _, out var t) && t.Length() < 1e-4f);

        var animation = new SkeletalAnimation
        {
            Name = "Lift",
            FrameCount = 10,
            Loop = false,
            Quaternion = false,
            Tracks = [new BoneTrack { BoneName = "Root", Curves = [new AnimationCurve { Target = 0x14, Interpolation = CurveInterpolation.Linear, Frames = [0, 10], Coefficients = [10, 10, 0, 0, 20, 0, 0, 0] }] }],
        };
        pose.Apply(animation, 5);
        Assert.Equal(15, pose.World[0].Translation.Y, 4);
        Assert.Equal(new Vector3(5, 15, 0), pose.World[1].Translation);
        // A bind-pose vertex at the child moves with it.
        Assert.Equal(new Vector3(5, 15, 0), Vector3.Transform(new Vector3(5, 10, 0), pose.Skinning[1]));
    }
}

public class VisibilityStateTests
{
    [Fact]
    public void PicksTheNormalStateAndNeverASituationalOne()
    {
        Assert.Equal("HackOffCapOn", ActorModel.PickDefaultVisibilityState(["CapOff", "CapOn", "HackOff", "HackOffCapOn", "HackOn"]));
        Assert.Equal("HatOn", ActorModel.PickDefaultVisibilityState(["HatOn"]));
        Assert.Null(ActorModel.PickDefaultVisibilityState(["Off", "Break1", "DemoStartWaterfall"]));
    }

    [Fact]
    public void CapturableActorsGoWithoutMariosCap()
    {
        Assert.Equal("HackOffCapOff", ActorModel.PickDefaultVisibilityState(["HackOffCapOff", "HackOffCapOn", "HackOnCapOff", "HackOnCapOn"], capturable: true));
        Assert.Equal("CapOff", ActorModel.PickDefaultVisibilityState(["CapOff", "CapOn"], capturable: true));
        Assert.Equal("HackOff", ActorModel.PickDefaultVisibilityState(["CapOn", "HackOff", "HackOn", "HackOnCapOff"], capturable: true));
    }

    [Fact]
    public void VisibilityFramesLoopOrClamp()
    {
        var anim = new VisibilityAnimation { Name = "v", FrameCount = 10, Loop = true, BoneNames = ["a"], BaseValues = [true], Curves = [] };
        Assert.Equal(3, anim.NormalizeFrame(23));
        var once = new VisibilityAnimation { Name = "v", FrameCount = 10, Loop = false, BoneNames = ["a"], BaseValues = [true], Curves = [] };
        Assert.Equal(10, once.NormalizeFrame(23));
    }
}

public class ActionTimelineTests
{
    private static readonly ActorEffectTable Table = BuildTable();

    private static ActorEffectTable BuildTable()
    {
        var table = new ActorEffectTable { ActorName = "Test", MatrixList = [] };
        ActorEffect Effect(string name, params EffectAction[] actions) => new()
        {
            Owner = table,
            Name = name,
            Resources = [new EffectResourceRef(name + "Set", null, null, null, null, null, null), new EffectResourceRef(name + "SetSand", "Sand", null, null, null, null, null)],
            Actions = actions,
            HitReactions = [],
            Flags = new HashSet<string>(),
            Raw = new Dictionary<string, object?>(),
        };
        table.Effects =
        [
            Effect("Step", new EffectAction("Run", 5, null, false)),
            Effect("Trail", new EffectAction("Run", 0, null, true)),
            Effect("Burst", new EffectAction("Run", 2, 8, false)),
            Effect("Once", new EffectAction("Run", -1, null, false)),
            Effect("Other", new EffectAction("Walk", 0, null, false)),
        ];
        return table;
    }

    [Fact]
    public void LoopingActionRestartsOneShotEffectsEveryLoop()
    {
        // 20-frame loop at time 50: Step starts at 5, 25, 45.
        var instances = ActionTimeline.Build(Table, "Run", 20, loop: true, time: 50, null, [], _ => 30f);
        var steps = instances.Where(i => i.Effect.Name == "Step").Select(i => i.StartTime).ToList();
        Assert.Equal([25f, 45f], steps); // the one at 5 has ended (lives 30 frames)
        Assert.DoesNotContain(instances, i => i.Effect.Name == "Other");
        // StartFrame -1 starts once, at the action's start (and has ended by frame 50).
        Assert.DoesNotContain(instances, i => i.Effect.Name == "Once");
        var early = ActionTimeline.Build(Table, "Run", 20, loop: true, time: 25, null, [], _ => 30f);
        Assert.Equal([0f], early.Where(i => i.Effect.Name == "Once").Select(i => i.StartTime));
    }

    [Fact]
    public void ContinuousEffectsAreNotRestartedWhileRunning()
    {
        var instances = ActionTimeline.Build(Table, "Run", 20, loop: true, time: 70, null, [], r => r.ResourceName == "TrailSet" ? null : 30f);
        Assert.Single(instances, i => i.Effect.Name == "Trail");
    }

    [Fact]
    public void EndFrameStopsEachLoopsInstance()
    {
        var bursts = ActionTimeline.Build(Table, "Run", 20, loop: true, time: 30, null, [], r => r.ResourceName == "BurstSet" ? null : 30f)
            .Where(i => i.Effect.Name == "Burst").ToList();
        Assert.Equal([(2f, (float?)8f), (22f, 28f)], bursts.Select(b => (b.StartTime, b.StopTime)));
    }

    [Fact]
    public void PicksFloorVariantsAndAddsManualEffects()
    {
        var manual = new[] { (Table.Effects.First(e => e.Name == "Other"), 3f) };
        var instances = ActionTimeline.Build(Table, "Run", 20, loop: false, time: 10, "Sand", manual, _ => 100f);
        Assert.All(instances, i => Assert.EndsWith("SetSand", i.Resource.ResourceName));
        Assert.Contains(instances, i => i.Effect.Name == "Other" && i.Cause == "manual" && i.StartTime == 3);
    }
}

public class ActorLoadingTests(CatalogFixture fixture, ITestOutputHelper output) : IClassFixture<CatalogFixture>
{
    private EffectCatalog Catalog => fixture.Catalog ?? throw new InvalidOperationException("No romfs");

    [RomFsFact]
    public void LoadsKuriboWithAnimationsAndEffects()
    {
        var actor = ActorLoader.Load(Catalog.RomFs, Catalog.Database, "Kuribo");
        output.WriteLine(string.Join("\n", actor.Warnings));
        var model = actor.Body.Model;
        Assert.True(model.Skeleton.Bones.Count > 10);
        Assert.NotEmpty(model.Meshes);
        Assert.All(model.Meshes, m =>
        {
            Assert.Equal(m.Positions.Length * 4, m.BoneWeights.Length);
            Assert.All(m.BoneIndices, b => Assert.InRange(b, 0, model.Skeleton.Bones.Count - 1));
            Assert.All(m.Indices, i => Assert.InRange(i, 0u, (uint)m.Positions.Length - 1));
        });
        Assert.Contains(model.Materials, m => m.Albedo != null);
        Assert.Equal("Kuribo", actor.EffectTableName);
        Assert.NotNull(actor.Effects);
        Assert.Contains("Run", actor.Actions);

        // Posing with an animation moves bones and keeps matrices finite.
        var run = actor.Body.GetAnimation("Run")!;
        var pose = new Pose(model.Skeleton);
        pose.Apply(run, 7);
        Assert.All(pose.World, m => Assert.False(float.IsNaN(m.M41) || float.IsNaN(m.M11)));
        Assert.Contains(Enumerable.Range(0, model.Skeleton.Bones.Count), i => Vector3.Distance(pose.World[i].Translation, model.Skeleton.BindWorld[i].Translation) > 0.5f);
    }

    [RomFsFact]
    public void LoadsMarioWithPartsAndPlayerAnimations()
    {
        var actor = ActorLoader.Load(Catalog.RomFs, Catalog.Database, "Mario");
        output.WriteLine(string.Join("\n", actor.Warnings));
        Assert.True(actor.Body.AnimationNames.Count > 400, $"{actor.Body.AnimationNames.Count} animations");
        Assert.Contains(actor.Parts, p => p.Name == "MarioHead" && p.JointName == "Head");
        Assert.Contains(actor.Parts, p => p.Name == "MarioFace");
        Assert.NotNull(actor.Effects);

        // Cap states are visibility animations the game sets from code; action-named ones stay with their actions.
        var head = actor.Parts.First(p => p.Name == "MarioHead").Model;
        Assert.Equal("CapOn", actor.DefaultVisibilityState(actor.Body));
        Assert.Equal("CapOn", actor.DefaultVisibilityState(head));
        Assert.Contains("CapOff", actor.VisibilityStates(head));
        Assert.DoesNotContain(actor.VisibilityStates(head), actor.Actions.Contains);
    }

    [RomFsFact]
    public void WildGoombasShowTheirOwnEyebrows()
    {
        // Kuribo's CapOn states swap its eyebrows for the ones pushed down by Mario's cap; Bowser's Cap is his own hat.
        var kuribo = ActorLoader.Load(Catalog.RomFs, Catalog.Database, "Kuribo");
        Assert.True(kuribo.Capturable);
        Assert.Equal("HackOffCapOff", kuribo.DefaultVisibilityState(kuribo.Body));
        var visibility = new Dictionary<string, bool>();
        kuribo.Body.GetVisibilityAnimation("HackOffCapOff")!.Evaluate(0, visibility);
        Assert.True(visibility["EyeBrow"]);
        Assert.False(visibility["EyeBrowCap"]);

        var koopa = ActorLoader.Load(Catalog.RomFs, Catalog.Database, "Koopa");
        Assert.False(koopa.Capturable);
        Assert.Equal("CapOn", koopa.DefaultVisibilityState(koopa.Body));
    }

    [RomFsFact]
    public void CityMayorWearsHerHatByDefault()
    {
        // HatOn hides the HairHatOff bone (the hair shown without the hat); no action has a skeletal animation by that name.
        var actor = ActorLoader.Load(Catalog.RomFs, Catalog.Database, "CityMayor");
        Assert.Equal("HatOn", actor.DefaultVisibilityState(actor.Body));
        var visibility = new Dictionary<string, bool>();
        var hatOn = actor.Body.GetVisibilityAnimation("HatOn")!;
        hatOn.Evaluate(hatOn.NormalizeFrame(30), visibility);
        Assert.False(visibility["HairHatOff"]);
        Assert.True(actor.Body.Model.Skeleton.Bones.First(b => b.Name == "HairHatOff").Visible);
    }
}
