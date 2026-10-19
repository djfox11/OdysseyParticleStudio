using System.Numerics;
using EffectLibrary.EFT2;

namespace OdysseyParticleStudio.Sim;

/// <summary>
/// Evaluation of the 8-key tables in EmitterStatic (colour, alpha, scale, param over particle life).
/// Matches the game's vertex shaders: piecewise-linear between keys, clamped to the first and last key.
/// </summary>
public static class KeyTable
{
    public static Vector3 Sample(AnimationKeyTable table, int count, float t)
    {
        count = Math.Min(count, table.Keys.Length);
        if (count <= 0)
            return Vector3.Zero;
        var keys = table.Keys;
        if (count == 1 || t <= keys[0].Time)
            return new Vector3(keys[0].X, keys[0].Y, keys[0].Z);
        for (int i = 1; i < count; i++)
        {
            if (t < keys[i].Time)
            {
                var a = keys[i - 1];
                var b = keys[i];
                float span = b.Time - a.Time;
                float u = span > 0 ? (t - a.Time) / span : 1;
                return Vector3.Lerp(new Vector3(a.X, a.Y, a.Z), new Vector3(b.X, b.Y, b.Z), u);
            }
        }
        var last = keys[count - 1];
        return new Vector3(last.X, last.Y, last.Z);
    }

    /// <summary>
    /// Normalized animation time for a particle, as computed in the vertex shader:
    /// looping animations use fract((age + random·loopRandom·loopRate) / loopRate), others age / life.
    /// </summary>
    public static float AnimationTime(float age, float life, float loopRate, float loopRandom, float random)
    {
        if (loopRate > 0)
        {
            float x = (age + random * loopRandom * loopRate) / loopRate;
            return x - MathF.Floor(x);
        }
        return life > 0 && !float.IsInfinity(life) ? age / life : 0;
    }
}

/// <summary>
/// An EA** emitter animation: keys in frames of emitter time, holding the end values, optionally looping.
/// Values are absolute (they replace the emitter's base value), which the SMO data confirms for rate,
/// translation, rotation (degrees), particle scale and velocities.
/// </summary>
public sealed class EmitterCurve
{
    private readonly EmitterAnimation.KeyFrame[] _keys;

    public bool Loop { get; }
    public bool RandomizeStart { get; }
    public float Length { get; }

    private EmitterCurve(EmitterAnimation animation)
    {
        _keys = animation.KeyFrames.OrderBy(k => k.Time).ToArray();
        Loop = animation.Loop;
        RandomizeStart = animation.RandomizeStartFrame;
        Length = _keys.Length > 0 ? _keys[^1].Time : 0;
    }

    public static EmitterCurve? From(EmitterAnimation animation) =>
        animation.Enable && animation.KeyFrames.Count > 0 ? new EmitterCurve(animation) : null;

    /// <param name="frame">Emitter time in frames.</param>
    /// <param name="startOffset">Per-instance offset (in frames) when <see cref="RandomizeStart"/> is set.</param>
    public Vector3 Evaluate(float frame, float startOffset = 0)
    {
        if (RandomizeStart)
            frame += startOffset;
        if (Loop && Length > 0)
            frame -= MathF.Floor(frame / Length) * Length;

        var keys = _keys;
        if (keys.Length == 1 || frame <= keys[0].Time)
            return new Vector3(keys[0].X, keys[0].Y, keys[0].Z);
        for (int i = 1; i < keys.Length; i++)
        {
            if (frame < keys[i].Time)
            {
                var a = keys[i - 1];
                var b = keys[i];
                float span = b.Time - a.Time;
                float u = span > 0 ? (frame - a.Time) / span : 1;
                return Vector3.Lerp(new Vector3(a.X, a.Y, a.Z), new Vector3(b.X, b.Y, b.Z), u);
            }
        }
        var last = keys[^1];
        return new Vector3(last.X, last.Y, last.Z);
    }
}

/// <summary>Closed-form motion used by the game's GPU-calculated particles.</summary>
public static class Motion
{
    /// <summary>
    /// Sum of a per-frame decay factor over <paramref name="t"/> frames: (1 − aᵗ)/(1 − a), or t when a = 1.
    /// Multiplies the initial velocity (air resistance) and the rotation speed (rotation resistance).
    /// </summary>
    public static float DecayIntegral(float decay, float t)
    {
        if (decay == 1f || decay <= 0f)
            return decay <= 0f ? MathF.Min(t, 1f) : t;
        // Double precision: near a = 1 the float form cancels catastrophically.
        double a = decay;
        return (float)((1 - Math.Pow(a, t)) / (1 - a));
    }

    /// <summary>Displacement due to gravity after t frames with air resistance a: g·(t − (aᵗ−1)/ln a)/(1 − a), or ½gt² when a = 1.</summary>
    public static float GravityIntegral(float decay, float t)
    {
        if (decay == 1f || decay <= 0f)
            return 0.5f * t * t;
        double a = decay, lnA = Math.Log(a);
        return (float)((t - (Math.Pow(a, t) - 1) / lnA) / (1 - a));
    }

    /// <summary>Particle offset from its emission position after <paramref name="age"/> frames.</summary>
    public static Vector3 Displacement(Vector3 velocity, Vector3 gravity, float airResistance, float age) =>
        velocity * DecayIntegral(airResistance, age) + gravity * GravityIntegral(airResistance, age);
}
