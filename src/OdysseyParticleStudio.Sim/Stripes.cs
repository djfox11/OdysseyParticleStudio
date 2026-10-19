using System.Buffers.Binary;
using System.Numerics;

namespace OdysseyParticleStudio.Sim;

/// <summary>Stripe plugins: EP01 connects an emitter's particles; EP02 and EP03 trail each particle's history.</summary>
public enum StripeKind { Connection = 1, History = 2, SuperHistory = 3 }

/// <summary>
/// A stripe plugin's settings. Layouts are inferred from SMO's data and from what the stripe vertex shaders read:
/// EP02 keeps the history length at 0x14; EP03 at 0x18, with the direction mode at 0x0, width from 0x20 to 0x24 and
/// alpha from 0x5C to 0x60 along the stripe.
/// </summary>
public sealed record StripeSettings(StripeKind Kind, int HistoryLength, int Mode, float AlphaStart, float AlphaEnd, float WidthStart, float WidthEnd)
{
    public static StripeSettings? Parse(string magic, byte[]? data)
    {
        if (data == null)
            return null;
        float F(int o) => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(o));
        int I(int o) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(o));
        return magic switch
        {
            "EP01" when data.Length >= 0x28 => new StripeSettings(StripeKind.Connection, 0, 0, 1, 1, 1, 1),
            "EP02" when data.Length >= 0x2C => new StripeSettings(StripeKind.History, Math.Clamp((int)F(0x14), 2, 256), 0, 1, 1, 1, 1),
            "EP03" when data.Length >= 0x64 => new StripeSettings(StripeKind.SuperHistory, Math.Clamp((int)F(0x18), 2, 256), I(0x0),
                F(0x5C), F(0x60), F(0x20), F(0x24)),
            _ => null,
        };
    }
}

/// <summary>
/// One stripe vertex, as the stripe shaders' sysEmitterPluginAttr0–3 (one layout serving all three plugins):
/// (position, ±half-width side), (direction or EP03's up axis, U or EP03's point index), (direction, point index),
/// (0, U, U, 0).
/// </summary>
public readonly record struct StripeVertex(Vector4 Attr0, Vector4 Attr1, Vector4 Attr2, Vector4 Attr3);

/// <summary>A ribbon as a triangle list, with the values its draw puts in sysEmitterPluginUniformBlock.</summary>
public sealed class Stripe
{
    public required StripeVertex[] Vertices { get; init; }
    public required int Points { get; init; }
    public required SimParticle Head { get; init; }
}

public static class StripeBuilder
{
    /// <param name="particles">The emitter's live particles at <paramref name="frame"/>.</param>
    /// <param name="history">The particle at an earlier frame, or null if it wasn't alive then.</param>
    /// <param name="emitter">The emitter's transform (EP03 can orient the ribbon by its Y axis).</param>
    public static List<Stripe> Build(StripeSettings settings, IReadOnlyList<SimParticle> particles, float frame,
        Func<SimParticle, float, SimParticle?> history, Matrix4x4 emitter)
    {
        var stripes = new List<Stripe>();
        var up = Vector3.Normalize(new Vector3(emitter.M21, emitter.M22, emitter.M23) is { } y && y.LengthSquared() > 0 ? y : Vector3.UnitY);
        if (settings.Kind == StripeKind.Connection)
        {
            // One ribbon through the particles in emission order, oldest first.
            var ordered = particles.OrderBy(p => p.Spawn.Birth).ThenBy(p => p.Index).ToList();
            if (ordered.Count >= 2)
                stripes.Add(Ribbon(settings, ordered.Select(p => (p.Position, p.Scale.X)).ToList(), ordered[^1], up));
            return stripes;
        }

        foreach (var p in particles)
        {
            // Newest point first: the particle now, then where it was 1, 2, … frames ago (while it was alive).
            var points = new List<(Vector3, float)> { (p.Position, p.Scale.X) };
            for (int k = 1; k < settings.HistoryLength && p.Age - k >= 0; k++)
            {
                if (history(p, frame - k) is not { } past)
                    break;
                points.Add((past.Position, past.Scale.X));
            }
            if (points.Count >= 2)
                stripes.Add(Ribbon(settings, points, p, up));
        }
        return stripes;
    }

    private static Stripe Ribbon(StripeSettings settings, List<(Vector3 Position, float Width)> points, SimParticle head, Vector3 up)
    {
        int n = points.Count;
        var columns = new (StripeVertex Plus, StripeVertex Minus)[n];
        for (int i = 0; i < n; i++)
        {
            var dir = points[Math.Max(0, i - 1)].Position - points[Math.Min(n - 1, i + 1)].Position;
            dir = dir.LengthSquared() > 1e-12f ? Vector3.Normalize(dir) : Vector3.UnitY;
            float u = (float)i / (n - 1);
            bool super = settings.Kind == StripeKind.SuperHistory;
            var attr1 = super ? new Vector4(up, i) : new Vector4(dir, u);
            var attr2 = new Vector4(dir, i);
            var attr3 = new Vector4(0, u, u, 0);
            float w = points[i].Width;
            columns[i] = (new StripeVertex(new Vector4(points[i].Position, w), attr1, attr2, attr3),
                          new StripeVertex(new Vector4(points[i].Position, -w), attr1, attr2, attr3));
        }

        var vertices = new StripeVertex[(n - 1) * 6];
        for (int i = 0; i < n - 1; i++)
        {
            var (a, b) = columns[i];
            var (c, d) = columns[i + 1];
            int o = i * 6;
            vertices[o] = a; vertices[o + 1] = b; vertices[o + 2] = c;
            vertices[o + 3] = c; vertices[o + 4] = b; vertices[o + 5] = d;
        }
        return new Stripe { Vertices = vertices, Points = n, Head = head };
    }
}
