using System.Diagnostics;
using System.Numerics;
using OdysseyParticleStudio.Models;
using OdysseyParticleStudio.Sim;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Smo.Actors;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.Preview;

/// <summary>A running effect on the actor, with the particles it has at the current time.</summary>
public sealed class ActorEffectRun
{
    public required EffectInstance Instance { get; init; }
    public required EffectSimulation Simulation { get; init; }

    /// <summary>The joint the effect is attached to, or null for the actor root.</summary>
    public required string? Joint { get; init; }

    /// <summary>True when the effect names a joint the skeleton doesn't have (a matrix the game registers in code).</summary>
    public required bool JointMissing { get; init; }

    public float LocalFrame { get; set; }
    public List<SimParticle> Particles { get; } = [];
}

/// <summary>
/// Plays an actor: one action (animation) from time 0, the effects the action triggers per EffectDataBase, and
/// effects started by hand. Everything is a pure function of the time, so scrubbing works like the effect preview.
/// </summary>
public sealed class ActorPlayer
{
    private readonly Dictionary<(string Effect, string Resource, float Start, float? Stop), ActorEffectRun> _runs = new();
    private readonly Dictionary<string, float?> _durations = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Matrix4x4[]> _bodyPoseByFrame = new();
    private readonly List<(ActorEffect Effect, float Time)> _manual = [];
    private Pose? _bodyPose;
    private readonly Dictionary<ActorPart, Pose> _partPoses = new();
    private SkeletalAnimation? _animation;
    private readonly Dictionary<ActorModel, string?> _visibilityStates = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, bool> _boneVisibility = new(StringComparer.Ordinal);
    private readonly Dictionary<ActorPart, Dictionary<string, bool>> _partVisibility = new();
    private EffectCatalog? _catalog;

    public Actor? Actor { get; private set; }
    public string? Action { get; private set; }
    public string? MaterialType { get; private set; }

    public float Time { get; set; }
    public bool Playing { get; set; } = true;
    public bool LoopPlayback { get; set; } = true;
    public float Speed { get; set; } = 1;

    /// <summary>
    /// The camera's orientation (its +Z towards the viewer), which EmitBillboard effects take. The preview applies the
    /// current camera at every frame instead of freezing it at emission, so orbiting keeps those effects facing you.
    /// </summary>
    public Quaternion CameraRotation { get; set; } = Quaternion.Identity;

    /// <summary>Effects running at <see cref="Time"/> (refreshed by <see cref="Evaluate"/>).</summary>
    public IReadOnlyList<ActorEffectRun> Runs => _activeRuns;
    private readonly List<ActorEffectRun> _activeRuns = [];

    public TimeSpan LastEvaluateTime { get; private set; }

    /// <summary>Frames in the current animation (0 if the action has no animation).</summary>
    public int FrameCount => _animation?.FrameCount ?? 0;
    public bool AnimationLoops => _animation?.Loop ?? false;

    /// <summary>Timeline length: three loops of a looping action, otherwise the animation plus a tail for effects to finish.</summary>
    public float Length => _animation is { Loop: true } a ? Math.Max(1, a.FrameCount) * 3 : Math.Max(1, FrameCount) + 90;

    public Pose? BodyPose => _bodyPose;
    public IReadOnlyDictionary<ActorPart, Pose> PartPoses => _partPoses;

    public void Show(Actor actor, EffectCatalog catalog)
    {
        if (ReferenceEquals(actor, Actor))
            return;
        Actor = actor;
        _catalog = catalog;
        _bodyPose = new Pose(actor.Body.Model.Skeleton);
        _partPoses.Clear();
        foreach (var part in actor.Parts)
            _partPoses[part] = new Pose(part.Model.Model.Skeleton);
        _durations.Clear();
        _visibilityStates.Clear();
        _visibilityStates[actor.Body] = actor.DefaultVisibilityState(actor.Body);
        foreach (var part in actor.Parts)
            _visibilityStates[part.Model] = actor.DefaultVisibilityState(part.Model);
        MaterialType = null;
        SetAction(DefaultAction(actor));
    }

    /// <summary>"Wait" if there is one (most actors idle with it), else the first action that triggers an effect, else the first animation.</summary>
    private static string? DefaultAction(Actor actor)
    {
        if (actor.Body.AnimationNames.Contains("Wait"))
            return "Wait";
        return actor.Effects?.Effects.SelectMany(e => e.Actions).Select(a => a.ActionName).FirstOrDefault(actor.Body.AnimationNames.Contains)
               ?? actor.Body.AnimationNames.FirstOrDefault();
    }

    public void SetAction(string? action)
    {
        Action = action;
        _animation = action != null ? Actor?.Body.GetAnimation(action) : null;
        _bodyPoseByFrame.Clear();
        _runs.Clear();
        _manual.Clear();
        Time = 0;
        Playing = true;
    }

    /// <summary>The visibility state (<see cref="ActorModel.VisibilityStates"/>) a model shows, or null for its bones' defaults.</summary>
    public string? VisibilityState(ActorModel model) => _visibilityStates.GetValueOrDefault(model);

    public void SetVisibilityState(ActorModel model, string? state) => _visibilityStates[model] = state;

    public void SetMaterialType(string? materialType)
    {
        MaterialType = materialType;
        _runs.Clear();
    }

    /// <summary>Starts an effect now (effects the game starts from code: hits, deaths, …).</summary>
    public void Fire(ActorEffect effect) => _manual.Add((effect, Time));

    public void ClearManual()
    {
        _manual.Clear();
        _runs.Clear();
    }

    public void Update(float deltaSeconds)
    {
        if (!Playing || Actor == null)
            return;
        Time += deltaSeconds * 60 * Speed;
        if (LoopPlayback && Time > Length)
        {
            Time = 0;
            _manual.Clear();
        }
    }

    /// <summary>Poses the models and evaluates every running effect at <see cref="Time"/>.</summary>
    public void Evaluate()
    {
        var actor = Actor;
        if (actor == null || _bodyPose == null || _catalog == null)
            return;
        var sw = Stopwatch.StartNew();

        PoseAt(Time);

        _activeRuns.Clear();
        var instances = ActionTimeline.Build(actor.Effects, Action ?? "", FrameCount, AnimationLoops, Time, MaterialType, _manual, Duration);
        foreach (var instance in instances)
        {
            var run = GetRun(instance);
            if (run == null)
                continue;
            run.LocalFrame = Time - instance.StartTime;
            if (run.Simulation.EndFrame is { } end && run.LocalFrame > end)
                continue;
            run.Simulation.Evaluate(run.LocalFrame, run.Particles);
            _activeRuns.Add(run);
        }
        LastEvaluateTime = sw.Elapsed;
    }

    private void PoseAt(float time)
    {
        var actor = Actor!;
        if (_animation != null)
            _bodyPose!.Apply(_animation, AnimationFrame(time));
        else
            _bodyPose!.Reset();

        foreach (var (part, pose) in _partPoses)
        {
            // Parts play their own animations with the action's name (e.g. Mario's face and hands).
            var anim = Action != null ? part.Model.GetAnimation(Action) : null;
            if (anim != null)
                pose.Apply(anim, anim.NormalizeFrame(time));
            else
                pose.Reset();

            if (!_partVisibility.TryGetValue(part, out var visibility))
                _partVisibility[part] = visibility = new Dictionary<string, bool>(StringComparer.Ordinal);
            EvaluateVisibility(part.Model, time, visibility);
        }

        EvaluateVisibility(actor.Body, time, _boneVisibility);
    }

    /// <summary>
    /// Bone visibility for a model: its visibility state, then the action's own visibility animation (if it has one),
    /// which overrides the bones it names. Bones neither names keep their default.
    /// </summary>
    private void EvaluateVisibility(ActorModel model, float time, Dictionary<string, bool> output)
    {
        output.Clear();
        if (VisibilityState(model) is { } state && model.GetVisibilityAnimation(state) is { } layer)
            layer.Evaluate(layer.NormalizeFrame(time), output);
        if (Action != null && model.GetVisibilityAnimation(Action) is { } action)
        {
            // The body's follows its skeletal animation's frame, so the two stay in step.
            float frame = ReferenceEquals(model, Actor!.Body) && _animation != null ? AnimationFrame(time) : action.NormalizeFrame(time);
            action.Evaluate(frame, output);
        }
    }

    private float AnimationFrame(float time) => _animation?.NormalizeFrame(time) ?? 0;

    /// <summary>World matrix of a part's root: its fix transform relative to the joint it follows.</summary>
    public Matrix4x4 PartWorld(ActorPart part)
    {
        int joint = part.JointName != null ? Actor!.Body.Model.Skeleton.IndexOf(part.JointName) : -1;
        return joint >= 0 ? part.LocalTransform * _bodyPose!.World[joint] : part.LocalTransform;
    }

    /// <summary>Whether a body mesh is drawn: its bone's visibility animation value, else the bone's default.</summary>
    public bool IsBodyMeshVisible(MeshData mesh)
    {
        var bone = Actor!.Body.Model.Skeleton.Bones[mesh.Bone];
        return _boneVisibility.TryGetValue(bone.Name, out bool visible) ? visible : bone.Visible;
    }

    /// <summary>Whether a part mesh is drawn (the part's own visibility animation for the action, else the bone default).</summary>
    public bool IsPartMeshVisible(ActorPart part, MeshData mesh)
    {
        var bone = part.Model.Model.Skeleton.Bones[mesh.Bone];
        return _partVisibility.TryGetValue(part, out var visibility) && visibility.TryGetValue(bone.Name, out bool visible) ? visible : bone.Visible;
    }

    private float? Duration(EffectResourceRef resource)
    {
        if (_durations.TryGetValue(resource.ResourceName, out var duration))
            return duration;
        var set = _catalog!.FindEmitterSets(resource.ResourceName).FirstOrDefault();
        duration = set != null ? new EffectSimulation(set).EndFrame : 0;
        _durations[resource.ResourceName] = duration;
        return duration;
    }

    private ActorEffectRun? GetRun(EffectInstance instance)
    {
        var key = (instance.Effect.Name, instance.Resource.ResourceName, instance.StartTime, instance.StopTime);
        if (_runs.TryGetValue(key, out var run))
            return run;
        var set = _catalog!.FindEmitterSets(instance.Resource.ResourceName).FirstOrDefault();
        if (set == null)
            return null;

        string? joint = instance.Resource.JointName ?? instance.Effect.JointName;
        var skeleton = Actor!.Body.Model.Skeleton;
        int jointIndex = joint != null ? skeleton.IndexOf(joint) : -1;
        var offset = instance.Resource.PosOffset ?? instance.Effect.PosOffset ?? Vector3.Zero;
        float scale = instance.Resource.Scale ?? instance.Effect.Scale ?? 1;
        var local = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(offset);
        float start = instance.StartTime;

        var flags = instance.Effect.Flags;
        var settings = new SimulationSettings
        {
            Seed = (uint)HashCode.Combine(instance.Effect.Name, start),
            TransformTrack = frame => local * Placement(flags, jointIndex, start, start + frame),
            StopEmissionFrame = instance.StopTime is { } stop ? stop - start : null,
        };
        run = new ActorEffectRun
        {
            Instance = instance,
            Simulation = new EffectSimulation(set, settings),
            Joint = joint,
            JointMissing = joint != null && jointIndex < 0,
        };
        _runs[key] = run;
        return run;
    }

    /// <summary>
    /// Where an effect is at an actor time, per its EffectDataBase flags: Emit* take the joint's translation, rotation
    /// and scale when the effect starts; Follow* keep tracking them afterwards; BindWorldAxisY keeps the effect upright
    /// (only the joint's heading). Without the Emit flag a component stays at the actor root's. EmitBillboard turns the
    /// effect to face the camera (EmitYBillboard: only its heading), overriding the joint's rotation (effects laid out in screen space, e.g. CityMayor's
    /// FavorabilityUp bursts, which looked squashed when turned with her head).
    /// </summary>
    private Matrix4x4 Placement(IReadOnlySet<string> flags, int joint, float startTime, float time)
    {
        Quaternion? billboard = flags.Contains("EmitBillboard") ? CameraRotation
            : flags.Contains("EmitYBillboard") ? HeadingOf(CameraRotation)
            : null;
        if (joint < 0)
            return billboard is { } facing ? Matrix4x4.CreateFromQuaternion(facing) : Matrix4x4.Identity;
        var (startScale, startRotation, startTranslation) = Decompose(JointWorld(joint, startTime));
        var (scale, rotation, translation) = Decompose(JointWorld(joint, time));

        var t = flags.Contains("FollowTrans") ? translation : flags.Contains("EmitTrans") ? startTranslation : Vector3.Zero;
        var r = flags.Contains("FollowRotate") ? rotation : flags.Contains("EmitRotate") ? startRotation : Quaternion.Identity;
        var s = flags.Contains("FollowScale") ? scale : flags.Contains("EmitScale") ? startScale : Vector3.One;
        if (billboard is { } face)
            r = face;
        else if (flags.Contains("BindWorldAxisY"))
            r = HeadingOf(r); // keep world up
        return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
    }

    /// <summary>A rotation about Y only, towards where <paramref name="rotation"/>'s +Z points on the ground plane.</summary>
    private static Quaternion HeadingOf(Quaternion rotation)
    {
        var forward = Vector3.Transform(Vector3.UnitZ, rotation);
        return Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(forward.X, forward.Z));
    }

    private static (Vector3 Scale, Quaternion Rotation, Vector3 Translation) Decompose(Matrix4x4 m) =>
        Matrix4x4.Decompose(m, out var s, out var r, out var t) ? (s, r, t) : (Vector3.One, Quaternion.Identity, m.Translation);

    /// <summary>A joint's world matrix at an actor time. Poses are cached per animation frame and interpolated in between.</summary>
    private Matrix4x4 JointWorld(int joint, float time)
    {
        float frame = AnimationFrame(time);
        int f0 = (int)MathF.Floor(frame);
        float t = frame - f0;
        var a = BodyWorldAt(f0)[joint];
        return t > 1e-4f ? Matrix4x4.Lerp(a, BodyWorldAt(f0 + 1)[joint], t) : a;
    }

    private Matrix4x4[] BodyWorldAt(int frame)
    {
        if (_animation != null)
            frame = (int)_animation.NormalizeFrame(frame);
        else
            frame = 0;
        if (_bodyPoseByFrame.TryGetValue(frame, out var world))
            return world;
        var pose = new Pose(Actor!.Body.Model.Skeleton);
        if (_animation != null)
            pose.Apply(_animation, frame);
        world = (Matrix4x4[])pose.World.Clone();
        _bodyPoseByFrame[frame] = world;
        return world;
    }

    /// <summary>Floor material variants the actor's effects define (e.g. Sand, Wet, Snow).</summary>
    public IReadOnlyList<string> MaterialTypes =>
        Actor?.Effects?.Effects.SelectMany(e => e.Resources).Select(r => r.MaterialType).OfType<string>()
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() ?? [];
}
