using System.Numerics;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.Sim;

/// <summary>
/// A child emitter: one instance of the child's emitter per parent particle, emitting from that particle.
/// <list type="bullet">
/// <item>Timing is when emission starts, as a percentage of the parent particle's life (95 ≈ "as the bubble pops");
/// one-shot children emit for Duration frames from there, others until the parent particle dies.</item>
/// <item>The instance's emitter follows the parent particle's position (and rotation when inherited); velocity, scale
/// and colour are inherited per the child's EmitterInheritance flags.</item>
/// </list>
/// Like the rest of the simulation, everything is a pure function of the frame.
/// </summary>
public sealed class ChildEmitterSimulation : IEmitterSimulation
{
    private readonly EmitterSimulation _parent;
    private readonly SimulationSettings _settings;
    private readonly EmitterDefinition _definition;
    private readonly EmitterSimulation _template;
    private readonly Dictionary<int, (ParticleSpawn Spawn, EmitterSimulation Instance)> _instances = new();
    private readonly float _timing;
    private readonly int _duration;
    private readonly bool _oneShot;

    public ChildEmitterSimulation(EmitterNode node, EmitterSimulation parent, int index, SimulationSettings settings)
    {
        _parent = parent;
        _settings = settings;
        _definition = new EmitterDefinition(node);
        Index = index;
        var emission = node.Data.Emission;
        _timing = Math.Clamp(emission.Timing, 0, 100) / 100f;
        _duration = (int)Math.Clamp(emission.Duration, 1, 100_000);
        _oneShot = emission.isOneTime;
        _template = new EmitterSimulation(_definition, index, settings);
    }

    public EmitterDefinition Definition => _definition;
    public int Index { get; }
    public EmitterSimulation Parent => _parent;

    public EmitterState StateAt(float frame)
    {
        // A representative instance: the most recently born one that exists.
        (ParticleSpawn Spawn, EmitterSimulation Instance)? latest = null;
        foreach (var i in _instances.Values)
            if (i.Spawn.Birth <= frame && (latest == null || i.Spawn.Birth > latest.Value.Spawn.Birth))
                latest = i;
        return latest is { } l ? l.Instance.StateAt(frame - l.Spawn.Birth) : _template.StateAt(frame);
    }

    public int Evaluate(float frame, List<SimParticle> output)
    {
        int added = 0;
        float childLife = float.IsInfinity(_definition.MaxLife) ? 100_000 : _definition.MaxLife;
        foreach (var spawn in _parent.SpawnsUntil(frame))
        {
            float parentLife = float.IsInfinity(spawn.Life) ? 100_000 : spawn.Life;
            if (frame - spawn.Birth > parentLife + childLife + (_oneShot ? _duration : 0))
                continue;
            var instance = GetInstance(spawn);
            int before = output.Count;
            instance.Evaluate(frame - spawn.Birth, output);
            for (int i = before; i < output.Count; i++)
            {
                var p = output[i];
                p.Emitter = Index;
                // Instances run on their own clock; GPU shaders take age as the effect frame minus birth.
                p.Spawn = p.Spawn with { Birth = p.Spawn.Birth + spawn.Birth };
                output[i] = p;
            }
            added += output.Count - before;
            if (added >= _settings.MaxParticlesPerEmitter)
                break;
        }
        return added;
    }

    public float? EndFrame => _parent.EndFrame is { } end && !float.IsInfinity(_definition.MaxLife)
        ? end + _definition.MaxLife + (_oneShot ? _duration : 0)
        : null;

    public int EmittedBy(float frame) =>
        _instances.Values.Where(i => i.Spawn.Birth <= frame).Sum(i => i.Instance.EmittedBy(frame - i.Spawn.Birth));

    private EmitterSimulation GetInstance(in ParticleSpawn spawn)
    {
        if (_instances.TryGetValue(spawn.Index, out var existing))
            return existing.Instance;

        var parentSpawn = spawn;
        bool infinite = float.IsInfinity(spawn.Life);
        int start = infinite ? 0 : (int)MathF.Round(_timing * spawn.Life);
        int? duration = _oneShot ? _duration : infinite ? null : Math.Max(1, (int)spawn.Life - start);
        var settings = new SimulationSettings
        {
            Seed = SimRandom.Combine(_settings.Seed, (uint)Index, (uint)spawn.Index),
            GravityScale = _settings.GravityScale,
            MaxParticlesPerEmitter = _settings.MaxParticlesPerEmitter,
            TransformTrack = frame => ParentTransform(parentSpawn, frame),
            Inheritance = frame => Inherit(parentSpawn, frame),
        };
        var instance = new EmitterSimulation(_definition.WithEmissionWindow(start, duration), Index, settings);
        _instances[spawn.Index] = (spawn, instance);
        return instance;
    }

    /// <summary>The parent particle at an instance frame, held at its last frame once it has died.</summary>
    private SimParticle? ParentAt(in ParticleSpawn spawn, float frame)
    {
        float age = float.IsInfinity(spawn.Life) ? Math.Max(0, frame) : Math.Clamp(frame, 0, Math.Max(0, spawn.Life - 0.01f));
        return _parent.TryEvaluate(spawn, spawn.Birth + age, out var particle) ? particle : null;
    }

    private bool InheritsRotation => _definition.Data.ChildInheritance.Rotate != 0;

    private Matrix4x4 ParentTransform(in ParticleSpawn spawn, float frame)
    {
        if (ParentAt(spawn, frame) is not { } p)
            return Matrix4x4.CreateTranslation(spawn.Position);
        var rotation = InheritsRotation
            ? Matrix4x4.CreateRotationX(p.Rotation.X) * Matrix4x4.CreateRotationY(p.Rotation.Y) * Matrix4x4.CreateRotationZ(p.Rotation.Z)
            : Matrix4x4.Identity;
        return rotation * Matrix4x4.CreateTranslation(p.Position);
    }

    private Inheritance Inherit(in ParticleSpawn spawn, float frame)
    {
        var flags = _definition.Data.ChildInheritance;
        if (ParentAt(spawn, frame) is not { } p)
            return default;

        Vector3? velocity = null;
        if (flags.Velocity != 0)
        {
            var world = p.Velocity * flags.VelocityRate;
            // Spawn velocities are emitter-local; with inherited rotation, bring the parent's velocity into that frame.
            if (InheritsRotation && Matrix4x4.Invert(ParentTransform(spawn, frame) with { M41 = 0, M42 = 0, M43 = 0 }, out var inverse))
                world = Vector3.TransformNormal(world, inverse);
            velocity = world;
        }

        // Scale: the parent particle's scale relative to its emitter's base scale (its animation and randomness).
        Vector3? scale = null;
        if (flags.Scale != 0)
        {
            var baseScale = _parent.Definition.Scale;
            scale = new Vector3(Ratio(p.Scale.X, baseScale.X), Ratio(p.Scale.Y, baseScale.Y), Ratio(p.Scale.Z, baseScale.Z)) * flags.ScaleRate;
        }

        Vector4? color0 = flags.Color0 != 0 || flags.Alpha0 != 0
            ? new Vector4(flags.Color0 != 0 ? new Vector3(p.Color0.X, p.Color0.Y, p.Color0.Z) : Vector3.One, flags.Alpha0 != 0 ? p.Color0.W : 1)
            : null;
        Vector4? color1 = flags.Color1 != 0 || flags.Alpha1 != 0
            ? new Vector4(flags.Color1 != 0 ? new Vector3(p.Color1.X, p.Color1.Y, p.Color1.Z) : Vector3.One, flags.Alpha1 != 0 ? p.Color1.W : 1)
            : null;
        return new Inheritance(velocity, scale, color0, color1);
    }

    private static float Ratio(float value, float baseValue) => MathF.Abs(baseValue) > 1e-6f ? value / baseValue : 1;
}
