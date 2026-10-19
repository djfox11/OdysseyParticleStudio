using System.Buffers.Binary;
using System.Numerics;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.Sim;

/// <summary>
/// Per-particle fields (F*** subsections). They are applied on CPU (type 0) and compute (type 2) emitters, which the
/// preview simulates on the CPU. Layouts are inferred from SMO's data (<c>Probe fields</c>); no reference describes
/// them, so names and semantics are best guesses (PLAN.md §14).
/// <para>Most fields end in a strength curve: key count, a constant 100, then 8 keys of (value, -, -, time) over
/// the particle's life. Every SMO field has one key whose value is 0, so a curve only applies with 2+ keys.</para>
/// </summary>
public abstract class ParticleField
{
    /// <summary>Order of application within a frame, following eft: random, magnet, spin, convergence, pos add, noise, collision.</summary>
    public abstract int Order { get; }

    /// <summary>Applies one frame of the field to a particle. Positions and velocities are emitter-local.</summary>
    public abstract void Step(ref FieldParticle p, in FieldFrame frame);

    public static ParticleField? Parse(string magic, byte[] data)
    {
        if (data == null)
            return null;
        var r = new FieldReader(data);
        return magic switch
        {
            "FRN1" when data.Length >= 0x1C + FieldCurve.Size => new RandomField(r.Vec3(0x0), Math.Max(1, r.Int(0xC)), r.Curve(0x1C)),
            "FRND" when data.Length >= 0x48 + FieldCurve.Size => new NoiseRandomField(r.Vec3(0x4), Math.Max(1, r.Int(0x10)),
                new Vector4(r.Float(0x1C), r.Float(0x20), r.Float(0x24), r.Float(0x28)),
                new Vector4(r.Float(0x2C), r.Float(0x30), r.Float(0x34), r.Float(0x38)), r.Curve(0x48)),
            "FMAG" when data.Length >= 0x20 + FieldCurve.Size => new MagnetField(r.Float(0x4), r.Vec3(0x8), r.Curve(0x20)),
            "FSPN" when data.Length >= 0xAC + FieldCurve.Size => new SpinField(r.Float(0x0), r.Int(0x4), r.Float(0x8), r.Curve(0x18), r.Curve(0xAC)),
            "FCOV" when data.Length >= 0x20 + FieldCurve.Size => new ConvergenceField(r.Vec3(0x4), r.Float(0x10), r.Curve(0x20)),
            "FPAD" when data.Length >= 0x1C + FieldCurve.Size => new PositionAddField(r.Int(0x0) != 0, r.Vec3(0x4), r.Curve(0x1C)),
            "FCLN" when data.Length >= 0x24 => new CurlNoiseField(r.Vec3(0x4), r.Vec3(0x10), r.Float(0x1C)),
            "FCOL" when data.Length >= 0x14 => new CollisionField(r.UShort(0x0), r.UShort(0x2) != 0, r.Float(0x4), r.Float(0x8), r.Int(0xC)),
            _ => null,
        };
    }
}

/// <summary>A particle's field-driven state: an offset added to its closed-form position, and the velocity carrying it.</summary>
public struct FieldParticle
{
    /// <summary>Closed-form (unfielded) local position and velocity this frame, multiplied by momentum.</summary>
    public Vector3 BasePosition, BaseVelocity;
    public Vector3 Offset, Velocity;
    public int Bounces;
    public bool Dead;

    public readonly Vector3 Position => BasePosition + Offset;
    public readonly Vector3 TotalVelocity => BaseVelocity + Velocity;
}

/// <summary>Per-frame inputs to a field step.</summary>
public readonly record struct FieldFrame(int Age, float Life, uint Seed, Matrix4x4 Transform)
{
    public float LifeRatio => Life > 0 && float.IsFinite(Life) ? Math.Clamp(Age / Life, 0, 1) : 0;
}

/// <summary>A field's strength over the particle's life (see <see cref="ParticleField"/>).</summary>
public readonly struct FieldCurve
{
    public const int Size = 8 + 8 * 16;
    private readonly (float Value, float Time)[] _keys;

    public FieldCurve((float Value, float Time)[] keys) => _keys = keys;

    public float At(float t)
    {
        if (_keys == null || _keys.Length < 2)
            return 1;
        if (t <= _keys[0].Time)
            return _keys[0].Value;
        for (int i = 1; i < _keys.Length; i++)
        {
            var (v1, t1) = _keys[i];
            if (t <= t1)
            {
                var (v0, t0) = _keys[i - 1];
                return t1 > t0 ? v0 + (v1 - v0) * (t - t0) / (t1 - t0) : v1;
            }
        }
        return _keys[^1].Value;
    }
}

internal readonly struct FieldReader(byte[] data)
{
    public int Int(int o) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(o));
    public int UShort(int o) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o));
    public float Float(int o) => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(o));
    public Vector3 Vec3(int o) => new(Float(o), Float(o + 4), Float(o + 8));

    public FieldCurve Curve(int o)
    {
        int count = Math.Clamp(Int(o), 0, 8);
        var keys = new (float, float)[count];
        for (int i = 0; i < count; i++)
            keys[i] = (Float(o + 8 + i * 16), Float(o + 8 + i * 16 + 12));
        return new FieldCurve(keys);
    }
}

/// <summary>FRN1: every <c>interval</c> frames, adds a random velocity within ±<c>velocity</c> per axis (eft's random field).</summary>
public sealed class RandomField(Vector3 velocity, int interval, FieldCurve curve) : ParticleField
{
    public override int Order => 0;

    public override void Step(ref FieldParticle p, in FieldFrame f)
    {
        if (f.Age % interval != 0)
            return;
        var rng = new SimRandom(SimRandom.Combine(f.Seed, (uint)f.Age, 0xF1E1D));
        p.Velocity += new Vector3(rng.NextSigned(), rng.NextSigned(), rng.NextSigned()) * velocity * curve.At(f.LifeRatio);
    }
}

/// <summary>
/// FRND: smooth random motion — a sum of four sine waves per axis (relative frequencies and amplitudes from the file,
/// the same in every SMO emitter) over a period in frames, with per-particle phases. Moves the particle by up to
/// <c>amplitude</c> per frame. Semantics are a guess.
/// </summary>
public sealed class NoiseRandomField(Vector3 amplitude, int period, Vector4 frequencies, Vector4 weights, FieldCurve curve) : ParticleField
{
    private readonly float _norm = 1f / MathF.Max(1e-4f, weights.X + weights.Y + weights.Z + weights.W);

    public override int Order => 0;

    public override void Step(ref FieldParticle p, in FieldFrame f)
    {
        var rng = new SimRandom(SimRandom.Combine(f.Seed, 0xA0153));
        float t = f.Age * MathF.Tau / period;
        Vector3 wave = default;
        for (int axis = 0; axis < 3; axis++)
        {
            float sum = 0;
            for (int k = 0; k < 4; k++)
                sum += weights[k] * MathF.Sin(frequencies[k] * t + rng.NextFloat() * MathF.Tau);
            wave[axis] = sum * _norm;
        }
        p.Offset += wave * amplitude * curve.At(f.LifeRatio);
    }
}

/// <summary>FMAG: accelerates particles towards a point (emitter-local), damped by their own velocity (eft's magnet).</summary>
public sealed class MagnetField(float power, Vector3 position, FieldCurve curve) : ParticleField
{
    public override int Order => 1;

    public override void Step(ref FieldParticle p, in FieldFrame f) =>
        p.Velocity += (position - p.Position - p.TotalVelocity) * power * curve.At(f.LifeRatio);
}

/// <summary>FSPN: rotates particles about an emitter axis (radians per frame) and pushes them away from it (units per frame).</summary>
public sealed class SpinField(float rotate, int axis, float outer, FieldCurve rotateCurve, FieldCurve outerCurve) : ParticleField
{
    public override int Order => 2;

    public override void Step(ref FieldParticle p, in FieldFrame f)
    {
        var pos = p.Position;
        float angle = rotate * rotateCurve.At(f.LifeRatio);
        var (s, c) = MathF.SinCos(angle);
        Vector3 rotated;
        Vector3 radial;
        switch (axis)
        {
            case 0:
                rotated = new Vector3(pos.X, pos.Y * c - pos.Z * s, pos.Y * s + pos.Z * c);
                radial = new Vector3(0, rotated.Y, rotated.Z);
                break;
            case 2:
                rotated = new Vector3(pos.X * c - pos.Y * s, pos.X * s + pos.Y * c, pos.Z);
                radial = new Vector3(rotated.X, rotated.Y, 0);
                break;
            default:
                rotated = new Vector3(pos.Z * s + pos.X * c, pos.Y, pos.Z * c - pos.X * s);
                radial = new Vector3(rotated.X, 0, rotated.Z);
                break;
        }
        if (outer != 0 && radial.LengthSquared() > 1e-8f)
            rotated += Vector3.Normalize(radial) * outer * outerCurve.At(f.LifeRatio);
        p.Offset += rotated - pos;
    }
}

/// <summary>FCOV: pulls particles a fraction of the way to a point (emitter-local) each frame.</summary>
public sealed class ConvergenceField(Vector3 position, float ratio, FieldCurve curve) : ParticleField
{
    public override int Order => 3;

    public override void Step(ref FieldParticle p, in FieldFrame f) =>
        p.Offset += (position - p.Position) * Math.Clamp(ratio * curve.At(f.LifeRatio), 0, 1);
}

/// <summary>FPAD: moves particles by a fixed amount per frame, in emitter or world axes.</summary>
public sealed class PositionAddField(bool world, Vector3 add, FieldCurve curve) : ParticleField
{
    public override int Order => 4;

    public override void Step(ref FieldParticle p, in FieldFrame f)
    {
        var delta = add * curve.At(f.LifeRatio);
        if (world && Matrix4x4.Invert(f.Transform with { M41 = 0, M42 = 0, M43 = 0 }, out var inverse))
            delta = Vector3.TransformNormal(delta, inverse);
        p.Offset += delta;
    }
}

/// <summary>
/// FCLN: curl noise. Moves particles along the curl of a 3D noise field by up to <c>power</c> per frame, the field
/// scrolling by <c>speed</c> per frame. The mapping from <c>scale</c> to noise frequency is a guess (larger = broader swirls).
/// </summary>
public sealed class CurlNoiseField(Vector3 speed, Vector3 power, float scale) : ParticleField
{
    private readonly float _frequency = 1f / (10f * MathF.Max(0.01f, scale));

    public override int Order => 5;

    public override void Step(ref FieldParticle p, in FieldFrame f)
    {
        var q = p.Position * _frequency + speed * f.Age;
        p.Offset += Noise.Curl(q) * power;
    }
}

/// <summary>
/// FCOL: a horizontal collision plane at height <c>y</c> (world when flagged, else emitter-local). Type 0 bounces with
/// <c>bounce</c> restitution up to <c>count</c> times (−1 = forever), then rests on the plane; type 1 kills the particle.
/// </summary>
public sealed class CollisionField(int type, bool world, float y, float bounce, int count) : ParticleField
{
    public override int Order => 6;

    public override void Step(ref FieldParticle p, in FieldFrame f)
    {
        var pos = p.Position;
        float height = world ? Vector3.Transform(pos, f.Transform).Y : pos.Y;
        if (height >= y)
            return;
        if (type == 1)
        {
            p.Dead = true;
            return;
        }
        // Lift back onto the plane (in local units, assuming an upright emitter) and reflect the vertical velocity.
        p.Offset.Y += y - height;
        var v = p.TotalVelocity;
        if (v.Y >= 0)
            return;
        bool canBounce = count < 0 || p.Bounces < count;
        float newY = canBounce ? -v.Y * bounce : 0;
        p.Velocity.Y += newY - v.Y;
        if (!canBounce)
            p.Velocity.X -= v.X * 0.2f; // resting: let it slide to a stop
        if (!canBounce)
            p.Velocity.Z -= v.Z * 0.2f;
        p.Bounces++;
    }
}

/// <summary>Gradient noise and its curl, for <see cref="CurlNoiseField"/>.</summary>
internal static class Noise
{
    public static Vector3 Curl(Vector3 p)
    {
        const float e = 0.01f;
        // Three decorrelated potentials; curl = ∇ × (ψ1, ψ2, ψ3) by forward differences.
        static float P(int i, Vector3 x) => Gradient(x + new Vector3(i * 31.4f, i * 17.7f, i * 47.1f));
        float p1 = P(0, p), p2 = P(1, p), p3 = P(2, p);
        float dz1 = P(0, p + new Vector3(0, 0, e)) - p1;
        float dy1 = P(0, p + new Vector3(0, e, 0)) - p1;
        float dx2 = P(1, p + new Vector3(e, 0, 0)) - p2;
        float dz2 = P(1, p + new Vector3(0, 0, e)) - p2;
        float dx3 = P(2, p + new Vector3(e, 0, 0)) - p3;
        float dy3 = P(2, p + new Vector3(0, e, 0)) - p3;
        return new Vector3(dy3 - dz2, dz1 - dx3, dx2 - dy1) / e;
    }

    /// <summary>Perlin-style gradient noise in about [−1, 1].</summary>
    public static float Gradient(Vector3 p)
    {
        var i = new Vector3(MathF.Floor(p.X), MathF.Floor(p.Y), MathF.Floor(p.Z));
        var f = p - i;
        var u = f * f * (new Vector3(3) - 2 * f);
        int x = (int)i.X, y = (int)i.Y, z = (int)i.Z;
        float Dot(int dx, int dy, int dz)
        {
            uint h = SimRandom.Combine(SimRandom.Combine((uint)(x + dx), (uint)(y + dy)), (uint)(z + dz));
            var g = new Vector3((h & 0xFF) / 127.5f - 1, ((h >> 8) & 0xFF) / 127.5f - 1, ((h >> 16) & 0xFF) / 127.5f - 1);
            return Vector3.Dot(g, f - new Vector3(dx, dy, dz));
        }
        float x00 = float.Lerp(Dot(0, 0, 0), Dot(1, 0, 0), u.X);
        float x10 = float.Lerp(Dot(0, 1, 0), Dot(1, 1, 0), u.X);
        float x01 = float.Lerp(Dot(0, 0, 1), Dot(1, 0, 1), u.X);
        float x11 = float.Lerp(Dot(0, 1, 1), Dot(1, 1, 1), u.X);
        return float.Lerp(float.Lerp(x00, x10, u.Y), float.Lerp(x01, x11, u.Y), u.Z);
    }
}

/// <summary>
/// Steps an emitter's fields per particle from birth. The closed-form motion is untouched, and fields accumulate an
/// offset on top of it, so emitters without fields are unaffected. Every step is kept per particle, so playing
/// forward costs one step per frame and earlier ages (scrubbing back, stripe history) are lookups. The result is a
/// pure function of the frame.
/// </summary>
public sealed class FieldIntegrator
{
    private readonly ParticleField[] _fields;
    private readonly float _airResistance;
    private const int MaxCachedSteps = 4_000_000;
    private readonly Dictionary<(int Index, float Birth), List<FieldParticle>> _steps = new();
    private int _cachedSteps;

    public FieldIntegrator(IEnumerable<ParticleField> fields, float airResistance)
    {
        _fields = fields.OrderBy(f => f.Order).ToArray();
        _airResistance = airResistance > 0 ? airResistance : 1;
    }

    /// <summary>
    /// The field offsets at <paramref name="age"/> and one frame later (frames, fractional); false if a field has
    /// killed the particle. <paramref name="baseAt"/> gives the closed-form local position at an age.
    /// </summary>
    public bool TryGetOffsets(in ParticleSpawn spawn, float age, Matrix4x4 transform, Func<float, Vector3> baseAt, out Vector3 offset, out Vector3 nextOffset)
    {
        int whole = (int)MathF.Floor(age);
        float fraction = age - whole;
        var key = (spawn.Index, spawn.Birth);
        uint seed = SimRandom.Combine((uint)spawn.Index, BitConverter.SingleToUInt32Bits(spawn.Random.X), BitConverter.SingleToUInt32Bits(spawn.Random.W));

        if (_cachedSteps > MaxCachedSteps)
        {
            _steps.Clear();
            _cachedSteps = 0;
        }
        if (!_steps.TryGetValue(key, out var states))
            _steps[key] = states = [default];
        // states[k] is the state after k steps; a dead particle stays dead, so its last state answers later ages.
        int step = Math.Min(whole, states.Count - 1);
        var state = states[step];
        var basePosition = baseAt(step);
        while (step < whole && !state.Dead)
        {
            Advance(ref state, step++, spawn.Life, seed, transform, baseAt, ref basePosition);
            states.Add(state);
            _cachedSteps++;
        }

        offset = nextOffset = default;
        if (state.Dead)
            return false;
        offset = state.Offset + state.Velocity * fraction;
        var next = state;
        Advance(ref next, step, spawn.Life, seed, transform, baseAt, ref basePosition);
        nextOffset = next.Dead ? offset : next.Offset + next.Velocity * fraction;
        return true;
    }

    /// <summary>One frame of every field; <paramref name="basePosition"/> is the closed-form position at <paramref name="step"/>, moved to the next.</summary>
    private void Advance(ref FieldParticle state, int step, float life, uint seed, Matrix4x4 transform, Func<float, Vector3> baseAt, ref Vector3 basePosition)
    {
        var nextBase = baseAt(step + 1);
        state.BasePosition = basePosition;
        state.BaseVelocity = nextBase - basePosition;
        basePosition = nextBase;
        var frame = new FieldFrame(step, life, seed, transform);
        foreach (var field in _fields)
            field.Step(ref state, frame);
        state.Offset += state.Velocity;
        state.Velocity *= _airResistance;
    }
}
