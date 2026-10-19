using System.Numerics;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.Sim;

public sealed class SimulationSettings
{
    /// <summary>Instance seed; changing it re-rolls every random value.</summary>
    public uint Seed { get; init; } = 1;

    /// <summary>Placement of the whole effect (the emitter set's matrix).</summary>
    public Matrix4x4 Transform { get; init; } = Matrix4x4.Identity;

    /// <summary>
    /// Placement as a function of the effect's frame (e.g. following an animated joint); overrides <see cref="Transform"/>.
    /// Must be a pure function of the frame so that evaluating any frame stays deterministic.
    /// </summary>
    public Func<float, Matrix4x4>? TransformTrack { get; init; }

    /// <summary>Frame from which no emitter emits any more (the effect was stopped); particles already born live on.</summary>
    public float? StopEmissionFrame { get; init; }

    /// <summary>
    /// What a child emitter takes from its parent particle at a frame: velocity (emitter-local), scale and colour
    /// multipliers. Null for top-level emitters.
    /// </summary>
    public Func<float, Inheritance>? Inheritance { get; init; }

    /// <summary>Multiplier on every emitter's gravity (a preview override; 1 = as authored).</summary>
    public float GravityScale { get; init; } = 1;

    /// <summary>Upper bound on particles returned per emitter per frame.</summary>
    public int MaxParticlesPerEmitter { get; init; } = 20_000;
}

/// <summary>Values a child emitter inherits from its parent particle (see <see cref="SimulationSettings.Inheritance"/>).</summary>
public readonly record struct Inheritance(Vector3? Velocity, Vector3? Scale, Vector4? Color0, Vector4? Color1);

/// <summary>An emitter of an effect instance: a top-level emitter, or a child emitter driven by its parent's particles.</summary>
public interface IEmitterSimulation
{
    EmitterDefinition Definition { get; }
    int Index { get; }

    /// <summary>The emitter's state at an effect frame (for a child emitter, a representative instance's).</summary>
    EmitterState StateAt(float frame);

    /// <summary>Appends the particles alive at <paramref name="frame"/>; returns how many were added.</summary>
    int Evaluate(float frame, List<SimParticle> output);

    /// <summary>Frame after which this emitter has no live particles, or null if it runs forever.</summary>
    float? EndFrame { get; }

    /// <summary>Particles emitted up to a frame.</summary>
    int EmittedBy(float frame);
}

/// <summary>
/// One emitter instance. Particle state at any frame is computed directly from the emission schedule,
/// so evaluating frame 300 and then frame 10 costs the same as evaluating frame 10 first.
/// </summary>
public sealed class EmitterSimulation : IEmitterSimulation
{
    private readonly SimulationSettings _settings;
    private readonly uint _seed;
    private readonly Vector3 _translationJitter;
    private readonly Vector3 _rotationJitter;
    private readonly float _animationOffset;
    private readonly FieldIntegrator? _fields;

    public EmitterDefinition Definition { get; }
    public EmissionSchedule Schedule { get; }
    public int Index { get; }

    public EmitterSimulation(EmitterDefinition definition, int index, SimulationSettings settings)
    {
        Definition = definition;
        Index = index;
        _settings = settings;
        _seed = definition.UsesFixedSeed
            ? SimRandom.Combine(definition.FixedSeed, (uint)index)
            : SimRandom.Combine(settings.Seed, (uint)index, SimRandom.Hash((uint)definition.Name.GetHashCode()));
        Schedule = new EmissionSchedule(definition, _seed, settings.StopEmissionFrame);

        var rng = new SimRandom(SimRandom.Combine(_seed, 0x7A5));
        _translationJitter = new Vector3(rng.NextSigned(), rng.NextSigned(), rng.NextSigned()) * definition.TranslationRandom;
        _rotationJitter = new Vector3(rng.NextSigned(), rng.NextSigned(), rng.NextSigned()) * definition.RotationRandom;
        _animationOffset = rng.NextFloat() * 1000;
        if (definition.Fields.Count > 0 && definition.Calc != CalcMode.GpuVertex)
            _fields = new FieldIntegrator(definition.Fields, definition.AirResistance);
    }

    /// <summary>Emitter transform, colours and animated parameters at an emitter frame.</summary>
    public EmitterState StateAt(float frame)
    {
        var def = Definition;
        var anims = def.Animations;
        Vector3 Anim(EmitterAnimRole role, Vector3 fallback) =>
            anims.TryGetValue(role, out var c) ? c.Evaluate(frame, _animationOffset) : fallback;

        var translation = Anim(EmitterAnimRole.EmitterTranslation, def.Translation) + _translationJitter;
        var rotation = anims.TryGetValue(EmitterAnimRole.EmitterRotationDegrees, out var rotCurve)
            ? rotCurve.Evaluate(frame, _animationOffset) * (MathF.PI / 180f)
            : def.Rotation;
        rotation += _rotationJitter;
        var scale = Anim(EmitterAnimRole.EmitterScale, def.EmitterScale);

        var transform = Matrix4x4.CreateScale(scale)
                      * Matrix4x4.CreateRotationX(rotation.X)
                      * Matrix4x4.CreateRotationY(rotation.Y)
                      * Matrix4x4.CreateRotationZ(rotation.Z)
                      * Matrix4x4.CreateTranslation(translation)
                      * (_settings.TransformTrack?.Invoke(frame) ?? _settings.Transform);

        var color0 = def.EmitterColor0;
        var color1 = def.EmitterColor1;
        var inheritance = _settings.Inheritance?.Invoke(frame);
        if (anims.TryGetValue(EmitterAnimRole.EmitterColor0, out var c0)) color0 = new Vector4(c0.Evaluate(frame, _animationOffset), color0.W);
        if (anims.TryGetValue(EmitterAnimRole.EmitterAlpha0, out var a0)) color0.W = a0.Evaluate(frame, _animationOffset).X;
        if (anims.TryGetValue(EmitterAnimRole.EmitterColor1, out var c1)) color1 = new Vector4(c1.Evaluate(frame, _animationOffset), color1.W);
        if (anims.TryGetValue(EmitterAnimRole.EmitterAlpha1, out var a1)) color1.W = a1.Evaluate(frame, _animationOffset).X;
        if (inheritance?.Color0 is { } inheritedColor0) color0 *= inheritedColor0;
        if (inheritance?.Color1 is { } inheritedColor1) color1 *= inheritedColor1;

        // EASL replaces the particle scale on all three axes (Z matters for mesh particles); an animation that leaves Z
        // at zero keeps X there so meshes aren't flattened.
        Vector3? particleScale = null;
        if (anims.TryGetValue(EmitterAnimRole.ParticleScale, out var ps))
        {
            var s = ps.Evaluate(frame, _animationOffset);
            particleScale = s with { Z = s.Z != 0 ? s.Z : s.X };
        }
        float? life = anims.TryGetValue(EmitterAnimRole.ParticleLife, out var pl) ? MathF.Max(1, pl.Evaluate(frame, _animationOffset).X) : null;

        // Emitter velocity for velocity inheritance: one-frame difference of the animated translation.
        var velocity = anims.ContainsKey(EmitterAnimRole.EmitterTranslation)
            ? Anim(EmitterAnimRole.EmitterTranslation, def.Translation) - (anims[EmitterAnimRole.EmitterTranslation].Evaluate(frame - 1, _animationOffset))
            : Vector3.Zero;

        return new EmitterState(
            transform,
            velocity,
            color0,
            color1,
            Anim(EmitterAnimRole.ShapeScale, def.VolumeFormScale),
            particleScale,
            life,
            Anim(EmitterAnimRole.OmniVelocity, new Vector3(def.OmniVelocity)).X,
            Anim(EmitterAnimRole.DirectionalVelocity, new Vector3(def.DirectionalVelocity)).X,
            anims.TryGetValue(EmitterAnimRole.Gravity, out var g) && def.Gravity != Vector3.Zero && def.Data.EmitterStatic.GravityScale != 0
                ? g.Evaluate(frame, _animationOffset).X / def.Data.EmitterStatic.GravityScale
                : 1,
            _settings.GravityScale,
            inheritance?.Velocity,
            inheritance?.Scale);
    }

    /// <summary>Appends the particles alive at <paramref name="frame"/>. Returns how many were added.</summary>
    public int Evaluate(float frame, List<SimParticle> output)
    {
        if (frame < 0)
            return 0;
        Schedule.EnsureUntil(frame);
        var events = Schedule.Events;
        int first = float.IsInfinity(Definition.MaxLife) ? 0 : Schedule.FirstEventAtOrAfter(frame - Definition.MaxLife);
        var current = StateAt(frame);
        int added = 0;

        for (int e = first; e < events.Count && events[e].Frame <= frame; e++)
        {
            var evt = events[e];
            var birthState = StateAt(evt.Frame);
            for (int i = 0; i < evt.Count; i++)
            {
                var spawn = ParticleSpawner.Spawn(Definition, _seed, evt, i, birthState);
                if (!ParticleEvaluator.TryEvaluate(Definition, spawn, frame, current, out var particle, _fields))
                    continue;
                if (Definition.AreaLoop is { } loop)
                {
                    // World positions only: GPU draws wrap in the shader, from the emitter-local state.
                    var (wrapped, alpha) = loop.Wrap(particle.Position, loop.Center(current.Transform));
                    particle.Position = wrapped;
                    particle.Color0.W *= alpha;
                }
                particle.Emitter = Index;
                output.Add(particle);
                if (++added >= _settings.MaxParticlesPerEmitter)
                    return added;
            }
        }
        return added;
    }

    public int EmittedBy(float frame) => Schedule.EmittedBy(frame);

    /// <summary>Every particle spawned at or before <paramref name="frame"/> (whether alive or not), in emission order.</summary>
    public IEnumerable<ParticleSpawn> SpawnsUntil(float frame)
    {
        if (frame < 0)
            yield break;
        Schedule.EnsureUntil(frame);
        var events = Schedule.Events;
        for (int e = 0; e < events.Count && events[e].Frame <= frame; e++)
        {
            var birthState = StateAt(events[e].Frame);
            for (int i = 0; i < events[e].Count; i++)
                yield return ParticleSpawner.Spawn(Definition, _seed, events[e], i, birthState);
        }
    }

    /// <summary>One spawned particle at a frame, if it is alive then.</summary>
    public bool TryEvaluate(in ParticleSpawn spawn, float frame, out SimParticle particle) =>
        ParticleEvaluator.TryEvaluate(Definition, spawn, frame, StateAt(frame), out particle, _fields);

    /// <summary>Frame after which this emitter has no live particles, or null if it runs forever.</summary>
    public float? EndFrame
    {
        get
        {
            if (!Definition.Emits)
                return Definition.StartFrame;
            float? end = Definition.EmissionEnd;
            if (_settings.StopEmissionFrame is { } stop)
                end = end is { } e ? MathF.Min(e, stop) : stop;
            if (end is not { } last || float.IsInfinity(Definition.MaxLife))
                return null;
            return last + Definition.MaxLife;
        }
    }
}

/// <summary>A running instance of an emitter set: one <see cref="EmitterSimulation"/> per top-level emitter.</summary>
public sealed class EffectSimulation
{
    public EmitterSetNode Set { get; }
    public SimulationSettings Settings { get; }
    /// <summary>Top-level emitters first (in set order), then their child emitters.</summary>
    public IReadOnlyList<IEmitterSimulation> Emitters { get; }

    public EffectSimulation(EmitterSetNode set, SimulationSettings? settings = null)
    {
        Set = set;
        Settings = settings ?? new SimulationSettings();
        var topLevel = set.Emitters.Select((e, i) => new EmitterSimulation(new EmitterDefinition(e), i, Settings)).ToList();
        var emitters = new List<IEmitterSimulation>(topLevel);
        // Children of top-level emitters, one per parent particle (SMO has no grandchildren).
        foreach (var parent in topLevel)
            foreach (var child in parent.Definition.Node.Children)
                emitters.Add(new ChildEmitterSimulation(child, parent, emitters.Count, Settings));
        Emitters = emitters;
    }

    /// <summary>Frame at which every particle is gone, or null if any emitter runs forever.</summary>
    public float? EndFrame
    {
        get
        {
            float end = 0;
            foreach (var emitter in Emitters)
            {
                if (emitter.EndFrame is not { } e)
                    return null;
                end = MathF.Max(end, e);
            }
            return end;
        }
    }

    /// <summary>Fills <paramref name="output"/> with every particle alive at <paramref name="frame"/>.</summary>
    public void Evaluate(float frame, List<SimParticle> output, ISet<int>? hiddenEmitters = null)
    {
        output.Clear();
        foreach (var emitter in Emitters)
            if (hiddenEmitters == null || !hiddenEmitters.Contains(emitter.Index))
                emitter.Evaluate(frame, output);
    }
}
