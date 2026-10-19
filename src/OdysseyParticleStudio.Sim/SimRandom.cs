using System.Numerics;

namespace OdysseyParticleStudio.Sim;

/// <summary>
/// Counter-based random numbers. Every particle derives its own stream from (seed, event, index), so any
/// particle can be regenerated in isolation; this is what makes scrubbing to an arbitrary frame exact.
/// The game's own generator is not reproduced, only the distributions.
/// </summary>
public struct SimRandom(uint seed)
{
    private uint _counter = seed;

    /// <summary>A well-mixed 32-bit hash (lowbias32).</summary>
    public static uint Hash(uint x)
    {
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;
        x *= 0x846CA68Bu;
        x ^= x >> 16;
        return x;
    }

    public static uint Combine(uint a, uint b) => Hash(a ^ (Hash(b) + 0x9E3779B9u + (a << 6) + (a >> 2)));

    public static uint Combine(uint a, uint b, uint c) => Combine(Combine(a, b), c);

    public uint NextUInt() => Hash(_counter += 0x9E3779B9u);

    /// <summary>Uniform in [0, 1).</summary>
    public float NextFloat() => (NextUInt() >> 8) * (1f / 16777216f);

    /// <summary>Uniform in [-1, 1).</summary>
    public float NextSigned() => NextFloat() * 2f - 1f;

    /// <summary>Uniform integer in [0, maxInclusive].</summary>
    public int NextInt(int maxInclusive) => maxInclusive <= 0 ? 0 : (int)(NextUInt() % (uint)(maxInclusive + 1));

    public Vector3 NextUnitVector()
    {
        float z = NextSigned();
        float phi = NextFloat() * MathF.Tau;
        float r = MathF.Sqrt(MathF.Max(0, 1 - z * z));
        return new Vector3(r * MathF.Cos(phi), z, r * MathF.Sin(phi));
    }

    /// <summary>Uniformly distributed inside the unit ball.</summary>
    public Vector3 NextInUnitSphere() => NextUnitVector() * MathF.Cbrt(NextFloat());

    public Vector4 NextVector4() => new(NextFloat(), NextFloat(), NextFloat(), NextFloat());
}
