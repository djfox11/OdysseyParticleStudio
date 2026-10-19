using System.Numerics;
using EffectLibrary;
using EffectLibrary.EFT2;

namespace OdysseyParticleStudio.Sim;

/// <summary>
/// Everything fixed at a particle's birth. These mirror the game's per-particle vertex attributes
/// (sysLocalPosAttr = position + life, sysLocalVecAttr = velocity + birth, sysRandomAttr, sysScaleAttr,
/// sysInitRotateAttr, sysEmtMat*), so the same records can later feed the game's own shaders.
/// </summary>
public struct ParticleSpawn
{
    public int Index;
    public float Birth;
    public float Life;
    public Vector3 Position;
    public Vector3 Velocity;
    public Vector4 Random;
    public Vector3 Scale;
    public float Momentum;
    public Vector3 InitRotation;
    public Vector3 RotationSign;
    public Matrix4x4 EmitterTransform;
}

/// <summary>A particle evaluated at a point in time, in world (effect) space.</summary>
public struct SimParticle
{
    public int Emitter;
    public int Index;
    public Vector3 Position;
    public Vector3 Velocity;
    public float Age;
    public float Life;
    /// <summary>Particle size in world units; Z applies to mesh particles.</summary>
    public Vector3 Scale;
    public Vector3 Rotation;
    public Vector4 Color0;
    public Vector4 Color1;
    public Vector4 Random;

    /// <summary>The particle's birth record (what the game uploads as per-particle vertex attributes).</summary>
    public ParticleSpawn Spawn;

    /// <summary>Position and velocity in the emitter's local space at the evaluated time (before <see cref="EmitterTransform"/>).</summary>
    public Vector3 LocalPosition;
    public Vector3 LocalVelocity;

    /// <summary>Emitter transform applied to this particle (birth-time transform for non-following emitters).</summary>
    public Matrix4x4 EmitterTransform;

    /// <summary>Age / life in [0, 1), or 0 for infinite-life particles.</summary>
    public readonly float NormalizedAge => float.IsInfinity(Life) ? 0 : Age / Life;
}

/// <summary>Emitter-level values at a frame: transform, colours and scales (the game's EmitterDynamic block).</summary>
public readonly record struct EmitterState(
    Matrix4x4 Transform,
    Vector3 Velocity,
    Vector4 Color0,
    Vector4 Color1,
    Vector3 ShapeScale,
    Vector3? ParticleScale,
    float? Life,
    float OmniVelocity,
    float DirectionalVelocity,
    float GravityScale,
    float GravityOverride = 1,
    Vector3? InheritedVelocity = null,
    Vector3? InheritedScale = null);

public static class ParticleSpawner
{
    public static ParticleSpawn Spawn(EmitterDefinition def, uint seed, EmissionEvent evt, int indexInEvent, in EmitterState state)
    {
        int index = evt.FirstParticle + indexInEvent;
        var rng = new SimRandom(SimRandom.Combine(seed, (uint)index, 0xBEEF));

        var random = rng.NextVector4();
        float baseLife = state.Life ?? def.Life;
        float life = def.InfiniteLife ? float.PositiveInfinity : MathF.Max(1, MathF.Floor(baseLife * (1 - rng.NextFloat() * def.LifeRandom)));

        var (position, outward) = VolumeSampler.Sample(def, ref rng, indexInEvent, evt.Count, state.ShapeScale);
        if (def.PositionRandom > 0)
            position += rng.NextInUnitSphere() * def.PositionRandom;

        // Velocity: omnidirectional (outward from the volume) + designated direction spread in a cone + random terms.
        var velocity = outward * state.OmniVelocity;
        if (state.DirectionalVelocity != 0)
            velocity += RandomInCone(def.DirectionalDir, def.DiffusionAngle, ref rng) * state.DirectionalVelocity;
        if (def.XZDiffusion != 0)
        {
            float a = rng.NextFloat() * MathF.Tau;
            velocity += new Vector3(MathF.Cos(a), 0, MathF.Sin(a)) * (rng.NextFloat() * def.XZDiffusion); // assumption
        }
        if (def.Diffusion != Vector3.Zero)
            velocity += new Vector3(rng.NextSigned(), rng.NextSigned(), rng.NextSigned()) * def.Diffusion; // assumption
        velocity *= 1 - rng.NextFloat() * def.VelocityRandom;
        velocity += state.Velocity * def.EmitterVelocityInherit;
        if (state.InheritedVelocity is { } inherited)
            velocity += inherited; // a child emitter taking its parent particle's velocity

        float scaleRandom = rng.NextFloat();
        var baseScale = state.ParticleScale ?? def.Scale;
        var scale = baseScale * (Vector3.One - scaleRandom * def.ScaleRandom) * (state.InheritedScale ?? Vector3.One);

        var sign = new Vector3(
            def.RotateReverseRandom.X && rng.NextFloat() < 0.5f ? -1 : 1,
            def.RotateReverseRandom.Y && rng.NextFloat() < 0.5f ? -1 : 1,
            def.RotateReverseRandom.Z && rng.NextFloat() < 0.5f ? -1 : 1);

        return new ParticleSpawn
        {
            Index = index,
            Birth = evt.Frame,
            Life = life,
            Position = position,
            Velocity = velocity,
            Random = random,
            Scale = scale,
            Momentum = 1 + rng.NextSigned() * def.MomentumRandom, // assumption: ± fraction of the motion
            InitRotation = def.RotateInit,
            RotationSign = sign,
            EmitterTransform = state.Transform,
        };
    }

    private static Vector3 RandomInCone(Vector3 axis, float halfAngle, ref SimRandom rng)
    {
        if (halfAngle <= 0)
            return axis;
        float cosTheta = 1 - rng.NextFloat() * (1 - MathF.Cos(halfAngle));
        float sinTheta = MathF.Sqrt(MathF.Max(0, 1 - cosTheta * cosTheta));
        float phi = rng.NextFloat() * MathF.Tau;
        var tangent = MathF.Abs(axis.Y) < 0.99f ? Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitY)) : Vector3.UnitX;
        var bitangent = Vector3.Cross(axis, tangent);
        return axis * cosTheta + (tangent * MathF.Cos(phi) + bitangent * MathF.Sin(phi)) * sinTheta;
    }
}

/// <summary>
/// Particle state at a time, as the game's vertex shaders compute it: closed-form motion with air resistance
/// and gravity, rotation with rotation resistance, and 8-key colour/alpha/scale tables over normalized life.
/// </summary>
public static class ParticleEvaluator
{
    public static bool TryEvaluate(EmitterDefinition def, in ParticleSpawn spawn, float frame, in EmitterState current, out SimParticle particle,
                                   FieldIntegrator? fields = null)
    {
        particle = default;
        float age = frame - spawn.Birth;
        if (age < 0 || age >= spawn.Life)
            return false;

        var gravity = def.Gravity * current.GravityScale * current.GravityOverride;
        var localGravity = def.WorldGravity ? Vector3.Zero : gravity;
        var start = spawn.Position;
        var velocity = spawn.Velocity;
        float momentum = spawn.Momentum;
        Vector3 BaseAt(float t) => start + Motion.Displacement(velocity, localGravity, def.AirResistance, t) * momentum;
        var local = BaseAt(age);
        var next = BaseAt(age + 1);

        var transform = def.Follow switch
        {
            FollowMode.None => spawn.EmitterTransform,
            FollowMode.PositionOnly => WithTranslation(spawn.EmitterTransform, current.Transform.Translation),
            _ => current.Transform,
        };
        if (fields != null)
        {
            if (!fields.TryGetOffsets(spawn, age, transform, BaseAt, out var offset, out var nextOffset))
                return false;
            local += offset;
            next += nextOffset;
        }
        var world = Vector3.Transform(local, transform);
        var worldNext = Vector3.Transform(next, transform);
        if (def.WorldGravity)
        {
            float g = Motion.GravityIntegral(def.AirResistance, age) * spawn.Momentum;
            world += gravity * g;
            worldNext += gravity * (Motion.GravityIntegral(def.AirResistance, age + 1) * spawn.Momentum);
        }

        float spin = Motion.DecayIntegral(def.RotateResistance, age);
        var r = spawn.Random;
        var randomCentered = new Vector3(r.X, r.Y, r.Z) - new Vector3(0.5f);
        // RotateAddRandom uses the average of two randoms per axis in the shader (x+y, y+z, x+z).
        var addRandom = new Vector3((r.X + r.Y) * 0.5f, (r.Y + r.Z) * 0.5f, (r.X + r.Z) * 0.5f) - new Vector3(0.5f);
        var rotation = spawn.RotationSign * spawn.InitRotation
                     + randomCentered * def.RotateInitRandom
                     + spin * spawn.RotationSign * (def.RotateAdd + addRandom * 2 * def.RotateAddRandom);
        rotation *= def.RotateAxisMask;

        var appearance = ParticleAppearance.Evaluate(def, age, spawn.Life, r);
        particle = new SimParticle
        {
            Index = spawn.Index,
            Position = world,
            Velocity = worldNext - world,
            Age = age,
            Life = spawn.Life,
            Scale = spawn.Scale * appearance.ScaleMultiplier,
            Rotation = rotation,
            Color0 = appearance.Color0 * current.Color0,
            Color1 = appearance.Color1 * current.Color1,
            Random = r,
            Spawn = spawn,
            LocalPosition = local,
            LocalVelocity = next - local,
            EmitterTransform = transform,
        };
        return true;
    }

    private static Matrix4x4 WithTranslation(Matrix4x4 m, Vector3 t)
    {
        m.Translation = t;
        return m;
    }
}

/// <summary>Per-particle colour, alpha and scale multipliers from the EmitterStatic tables.</summary>
public static class ParticleAppearance
{
    public readonly record struct Result(Vector4 Color0, Vector4 Color1, Vector3 ScaleMultiplier);

    public static Result Evaluate(EmitterDefinition def, float age, float life, Vector4 random)
    {
        var d = def.Data;
        var st = d.EmitterStatic;
        var pd = d.ParticleData;
        var pc = d.ParticleColor;

        var c0 = Color(pc.Color0Type, st.Color0, (int)st.NumColor0Keys, new Vector3(pc.Color0R, pc.Color0G, pc.Color0B),
                       age, life, pd.LoopColor0 ? pd.Color0LoopRate : 0, pd.LoopRandomColor0, random);
        var c1 = Color(pc.Color1Type, st.Color1, (int)st.NumColor1Keys, new Vector3(pc.Color1R, pc.Color1G, pc.Color1B),
                       age, life, pd.LoopColor1 ? pd.Color1LoopRate : 0, pd.LoopRandomColor1, random);
        float a0 = Color(pc.Alpha0Type, st.Alpha0, (int)st.NumAlpha0Keys, new Vector3(pc.Alpha0),
                         age, life, pd.LoopAlpha0 ? pd.Alpha0LoopRate : 0, pd.LoopRandomAlpha0, random).X;
        float a1 = Color(pc.Alpha1Type, st.Alpha1, (int)st.NumAlpha1Keys, new Vector3(pc.Alpha1),
                         age, life, pd.LoopAlpha1 ? pd.Alpha1LoopRate : 0, pd.LoopRandomAlpha1, random).X;

        var scale = Vector3.One;
        if (st.NumScaleKeys > 0)
        {
            float t = KeyTable.AnimationTime(age, life, pd.ScaleLoop ? pd.ScaleLoopRate : 0, pd.ScaleLoopRandom ? 1 : 0, random.X);
            scale = KeyTable.Sample(st.ScaleAnim, (int)st.NumScaleKeys, t);
        }

        float colorScale = st.ColorScale;
        return new Result(new Vector4(c0 * colorScale, a0), new Vector4(c1 * colorScale, a1), scale);
    }

    private static Vector3 Color(ColorType type, AnimationKeyTable table, int keys, Vector3 constant,
                                 float age, float life, int loopRate, bool loopRandom, Vector4 random)
    {
        switch (type)
        {
            case ColorType.Constant:
                return constant;
            case ColorType.Random when keys > 0:
                // Assumption: "random" picks one of the table's keys per particle.
                return KeyAt(table, Math.Min(keys - 1, (int)(random.Y * keys)));
            case ColorType.Animated8Key when keys > 0:
            case (ColorType)3 when keys > 0: // unnamed in EffectLibrary; treated as animated until verified
                float t = KeyTable.AnimationTime(age, life, loopRate, loopRandom ? 1 : 0, random.X);
                return KeyTable.Sample(table, keys, t);
            default:
                return constant;
        }
    }

    private static Vector3 KeyAt(AnimationKeyTable table, int i) => new(table.Keys[i].X, table.Keys[i].Y, table.Keys[i].Z);
}
