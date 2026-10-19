using System.Numerics;

namespace OdysseyParticleStudio.Sim;

/// <summary>
/// Picks emission positions inside an emitter's volume, plus the "outward" direction used by omnidirectional
/// velocity. Shape conventions (circles in the XZ plane, cylinders along Y, latitude measured from +Y,
/// caliber = filled fraction of the radius) follow eft/nn::vfx conventions and are not yet verified in game.
/// </summary>
public static class VolumeSampler
{
    public static (Vector3 Position, Vector3 Direction) Sample(EmitterDefinition def, ref SimRandom rng, int index, int countInEvent, Vector3 shapeScale)
    {
        var r = def.VolumeRadius * shapeScale;
        float sweepStart = def.SweepStart + (def.SweepStartRandom ? rng.NextFloat() * MathF.Tau : 0);
        float sweep = def.SweepLongitude > 0 ? def.SweepLongitude : MathF.Tau;

        switch (def.Shape)
        {
            case VolumeShape.Circle:
            case VolumeShape.CircleDiv:
            case VolumeShape.CircleFill:
            {
                float a = Angle(def, ref rng, index, sweepStart, sweep, def.Shape == VolumeShape.CircleDiv);
                var dir = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                float k = def.Shape == VolumeShape.CircleFill ? FillFactor(def, ref rng, 2) : 1;
                return (new Vector3(dir.X * r.X, 0, dir.Z * r.Z) * k, dir);
            }

            case VolumeShape.Sphere:
            case VolumeShape.SphereFill:
            case VolumeShape.SphereDiv:
            case VolumeShape.SphereDiv64:
            {
                Vector3 dir;
                if (def.Shape is VolumeShape.SphereDiv or VolumeShape.SphereDiv64)
                {
                    int count = Math.Max(1, def.DivideCount + rng.NextInt(def.DivideCountRandom));
                    // Assumption: a burst covering the whole table walks it in order; smaller bursts pick at random.
                    int slot = countInEvent >= count ? index % count : (int)(rng.NextUInt() % (uint)count);
                    dir = FibonacciDirection(slot, count);
                }
                else
                {
                    float lat = def.SweepLatitude > 0 ? def.SweepLatitude : MathF.PI;
                    float cosLat = 1 - rng.NextFloat() * (1 - MathF.Cos(lat)); // uniform area within the latitude cap
                    float sinLat = MathF.Sqrt(MathF.Max(0, 1 - cosLat * cosLat));
                    float a = Angle(def, ref rng, index, sweepStart, sweep, false);
                    dir = OrientLatitude(new Vector3(sinLat * MathF.Cos(a), cosLat, sinLat * MathF.Sin(a)), def.LatitudeAxis);
                }
                float k = def.Shape == VolumeShape.SphereFill ? FillFactor(def, ref rng, 3) : 1;
                return (dir * r * k, dir);
            }

            case VolumeShape.Cylinder:
            case VolumeShape.CylinderFill:
            {
                float a = Angle(def, ref rng, index, sweepStart, sweep, false);
                var dir = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                float k = def.Shape == VolumeShape.CylinderFill ? FillFactor(def, ref rng, 2) : 1;
                float y = rng.NextSigned() * r.Y;
                return (new Vector3(dir.X * r.X * k, y, dir.Z * r.Z * k), dir);
            }

            case VolumeShape.Box:
            {
                // Uniform over the surface: pick a face weighted by its area.
                float ax = r.Y * r.Z, ay = r.X * r.Z, az = r.X * r.Y;
                float pick = rng.NextFloat() * (ax + ay + az);
                float s = rng.NextFloat() < 0.5f ? -1 : 1;
                var p = pick < ax ? new Vector3(s * r.X, rng.NextSigned() * r.Y, rng.NextSigned() * r.Z)
                      : pick < ax + ay ? new Vector3(rng.NextSigned() * r.X, s * r.Y, rng.NextSigned() * r.Z)
                      : new Vector3(rng.NextSigned() * r.X, rng.NextSigned() * r.Y, s * r.Z);
                return (p, SafeNormalize(p, ref rng));
            }

            case VolumeShape.BoxFill:
            {
                var p = new Vector3(rng.NextSigned() * r.X, rng.NextSigned() * r.Y, rng.NextSigned() * r.Z);
                return (p, SafeNormalize(p, ref rng));
            }

            case VolumeShape.Line:
            case VolumeShape.LineDiv:
            {
                float u;
                if (def.Shape == VolumeShape.LineDiv)
                {
                    int div = Math.Max(1, def.DivideCount + rng.NextInt(def.DivideCountRandom));
                    u = div <= 1 ? 0.5f : (index % div) / (float)(div - 1);
                }
                else
                    u = rng.NextFloat();
                // LineCenter shifts the segment (0 = centred, -1 = ending at the origin).
                float x = (u - 0.5f + def.LineCenter * 0.5f) * def.LineLength * shapeScale.X;
                return (new Vector3(x, 0, 0), rng.NextUnitVector());
            }

            case VolumeShape.Rectangle:
            {
                // Perimeter of an XZ rectangle.
                float perimeter = 4 * (r.X + r.Z);
                float t = rng.NextFloat() * perimeter;
                Vector3 p;
                if (t < 2 * r.X) p = new Vector3(-r.X + t, 0, -r.Z);
                else if ((t -= 2 * r.X) < 2 * r.Z) p = new Vector3(r.X, 0, -r.Z + t);
                else if ((t -= 2 * r.Z) < 2 * r.X) p = new Vector3(r.X - t, 0, r.Z);
                else p = new Vector3(-r.X, 0, r.Z - (t - 2 * r.X));
                return (p, SafeNormalize(p, ref rng));
            }

            case VolumeShape.Primitive when def.VolumeMesh is { Positions.Length: > 0 } mesh:
            {
                int v = def.PrimitiveRandomVertex ? (int)(rng.NextUInt() % (uint)mesh.Positions.Length) : index % mesh.Positions.Length;
                var n = mesh.Normals[v];
                return (mesh.Positions[v] * r, n.LengthSquared() > 0 ? Vector3.Normalize(n) : rng.NextUnitVector());
            }

            default:
                return (Vector3.Zero, rng.NextUnitVector());
        }
    }

    private static float Angle(EmitterDefinition def, ref SimRandom rng, int index, float sweepStart, float sweep, bool divided)
    {
        if (divided)
        {
            int div = def.DivideCount + rng.NextInt(def.DivideCountRandom);
            // A full circle spaces points over 360°; a partial arc includes both ends.
            bool full = MathF.Abs(sweep - MathF.Tau) < 1e-3f;
            float step = full || div <= 1 ? sweep / div : sweep / (div - 1);
            return sweepStart + step * (index % div);
        }
        return sweepStart + rng.NextFloat() * sweep + rng.NextSigned() * def.SurfacePositionRandom;
    }

    /// <summary>Radius factor uniform over the shell between (1 − caliber)·r and r.</summary>
    private static float FillFactor(EmitterDefinition def, ref SimRandom rng, int dimensions)
    {
        float inner = MathF.Pow(1 - def.CaliberRatio, dimensions);
        float u = inner + (1 - inner) * rng.NextFloat();
        return dimensions == 2 ? MathF.Sqrt(u) : MathF.Cbrt(u);
    }

    /// <summary>Evenly spread directions on a sphere (stand-in for nn::vfx's fixed direction tables).</summary>
    public static Vector3 FibonacciDirection(int i, int count)
    {
        if (count <= 1)
            return Vector3.UnitY;
        float y = 1 - 2 * (i + 0.5f) / count;
        float radius = MathF.Sqrt(MathF.Max(0, 1 - y * y));
        float theta = MathF.PI * (3 - MathF.Sqrt(5)) * i;
        return new Vector3(radius * MathF.Cos(theta), y, radius * MathF.Sin(theta));
    }

    /// <summary>Rotates a +Y-centred direction to the configured latitude axis (0 +X, 1 −X, 2 +Y, 3 −Y, 4 +Z, 5 −Z).</summary>
    private static Vector3 OrientLatitude(Vector3 d, int axis) => axis switch
    {
        0 => new Vector3(d.Y, -d.X, d.Z),
        1 => new Vector3(-d.Y, d.X, d.Z),
        3 => new Vector3(d.X, -d.Y, -d.Z),
        4 => new Vector3(d.X, -d.Z, d.Y),
        5 => new Vector3(d.X, d.Z, -d.Y),
        _ => d,
    };

    private static Vector3 SafeNormalize(Vector3 v, ref SimRandom rng) =>
        v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : rng.NextUnitVector();
}
