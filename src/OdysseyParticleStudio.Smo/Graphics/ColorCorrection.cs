using System.Buffers.Binary;
using System.Numerics;
using OdysseyParticleStudio.Formats;

namespace OdysseyParticleStudio.Smo.Graphics;

/// <summary>
/// A preset's colour correction (GraphicsPreset/&lt;name&gt;.baglcc, agl::pfx::ColorCorrection), baked into the 8×8×8 LUT
/// alHdrCompose samples after tone mapping. The maths follows agl's own CPU path (ColorCorrection::convRGB_,
/// calcToyCamera_, calcRGB_): the "toy camera" grade, then hue/saturation/brightness in HSV, the per-channel level
/// curves, and gamma.
/// </summary>
public sealed class ColorCorrection
{
    public const int LutSize = 8;

    private static readonly Vector3 Luma = new(0.298912f, 0.586611f, 0.114478f);

    public bool Enabled { get; init; }
    public float Hue { get; init; }
    public float Saturation { get; init; } = 1;
    public float Brightness { get; init; } = 1;
    public float Gamma { get; init; } = 1;

    public bool ToyCamera { get; init; }
    public Vector4 ToyOffset1 { get; init; }
    public Vector4 ToyOffset2 { get; init; }
    public Vector4 ToyLevel1 { get; init; } = Vector4.One;
    public Vector4 ToyLevel2 { get; init; } = Vector4.One;
    public float ToySaturation1 { get; init; } = 1;
    public float ToySaturation2 { get; init; } = 1;
    public float ToyBrightness { get; init; } = 1;
    public float ToyContrast { get; init; } = 1;
    public Vector4 ToyMulColor { get; init; } = Vector4.One;

    /// <summary>Level curves for R, G, B (sead Hermite 2D: (x, y, tangent) triples); null entries are identity.</summary>
    public IReadOnlyList<float[]?> Curves { get; init; } = [null, null, null];

    public static ColorCorrection Parse(ReadOnlyMemory<byte> data)
    {
        var obj = Aamp.Read(data).FindObject("color_correction") ?? throw new InvalidDataException("No color_correction object.");
        float F(string name, float fallback) => obj.Find(name)?.AsFloat() ?? fallback;
        Vector4 V(string name, Vector4 fallback) => obj.Find(name) is { } p ? new Vector4(p.AsFloats(4)) : fallback;
        var curves = new float[]?[3];
        if (obj.Find("level") is { Type: AampParameter.Curve4 } level)
        {
            for (int c = 0; c < 3; c++)
            {
                var span = level.Value.Span[(c * 128)..];
                int numUse = (int)BinaryPrimitives.ReadUInt32LittleEndian(span);
                int type = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
                if (type != 7 || numUse < 3 || numUse > 30)
                    continue; // only Hermite 2D occurs in SMO
                var points = new float[numUse];
                for (int i = 0; i < numUse; i++)
                    points[i] = BinaryPrimitives.ReadSingleLittleEndian(span[(8 + i * 4)..]);
                curves[c] = points;
            }
        }
        return new ColorCorrection
        {
            Enabled = obj.Find("enable")?.AsBool() ?? false,
            Hue = F("hue", 0),
            Saturation = F("saturation", 1),
            Brightness = F("brightness", 1),
            Gamma = F("gamma", 1),
            ToyCamera = obj.Find("toycam_enable")?.AsBool() ?? false,
            ToyOffset1 = V("toycam_offset1", Vector4.Zero),
            ToyOffset2 = V("toycam_offset2", Vector4.Zero),
            ToyLevel1 = V("toycam_level1", Vector4.One),
            ToyLevel2 = V("toycam_level2", Vector4.One),
            ToySaturation1 = F("toycam_saturation1", 1),
            ToySaturation2 = F("toycam_saturation2", 1),
            ToyBrightness = F("toycam_brightness", 1),
            ToyContrast = F("toycam_contrast", 1),
            ToyMulColor = V("toycam_mul_color", Vector4.One),
            Curves = curves,
        };
    }

    /// <summary>Whether applying it changes anything (disabled or all-neutral corrections are skipped).</summary>
    public bool IsIdentity
    {
        get
        {
            if (!Enabled)
                return true;
            for (int i = 0; i < LutSize; i++)
            {
                float x = i / (LutSize - 1f);
                var c = Apply(new Vector3(x, x * 0.5f, 1 - x));
                if (Vector3.DistanceSquared(c, new Vector3(x, x * 0.5f, 1 - x)) > 1e-6f)
                    return false;
            }
            return true;
        }
    }

    /// <summary>The LUT as RGBA8 (red fastest, then green, then blue), each texel the corrected colour of its grid point.</summary>
    public byte[] BakeLut()
    {
        var texels = new byte[LutSize * LutSize * LutSize * 4];
        for (int b = 0; b < LutSize; b++)
        for (int g = 0; g < LutSize; g++)
        for (int r = 0; r < LutSize; r++)
        {
            var c = Vector3.Clamp(Apply(new Vector3(r, g, b) / (LutSize - 1)), Vector3.Zero, Vector3.One);
            int i = ((b * LutSize + g) * LutSize + r) * 4;
            texels[i] = (byte)MathF.Round(c.X * 255);
            texels[i + 1] = (byte)MathF.Round(c.Y * 255);
            texels[i + 2] = (byte)MathF.Round(c.Z * 255);
            texels[i + 3] = 255;
        }
        return texels;
    }

    /// <summary>The correction of one colour (in [0, 1], after tone mapping).</summary>
    public Vector3 Apply(Vector3 color)
    {
        if (!Enabled)
            return color;
        if (ToyCamera)
            color = ApplyToyCamera(color);

        // RGB → HSV, then hue shift, saturation and brightness scale, and back.
        float max = MathF.Max(color.X, MathF.Max(color.Y, color.Z)), min = MathF.Min(color.X, MathF.Min(color.Y, color.Z));
        float h = 0;
        if (max != min)
        {
            float d = max - min;
            float rc = (max - color.X) / d, gc = (max - color.Y) / d, bc = (max - color.Z) / d;
            h = max == color.X ? bc - gc : max == color.Y ? 2 + rc - bc : 4 + gc - rc;
            h /= 6;
            if (h < 0) h += 1;
        }
        float s = max == 0 ? 0 : (max - min) / max;
        h += Hue / 360;
        if (h >= 1) h -= 1;
        if (h < 0) h += 1;
        s *= Saturation;
        float v = max * Brightness;
        float sector = h * 6;
        int i = (int)MathF.Floor(sector);
        float f = sector - i;
        float p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        color = i switch
        {
            0 => new Vector3(v, t, p),
            1 => new Vector3(q, v, p),
            2 => new Vector3(p, v, t),
            3 => new Vector3(p, q, v),
            4 => new Vector3(t, p, v),
            5 => new Vector3(v, p, q),
            _ => Vector3.Zero,
        };

        color = new Vector3(Curve(0, color.X), Curve(1, color.Y), Curve(2, color.Z));
        float inverseGamma = 1 / Gamma;
        return new Vector3(Pow(color.X, inverseGamma), Pow(color.Y, inverseGamma), Pow(color.Z, inverseGamma));
    }

    private Vector3 ApplyToyCamera(Vector3 c)
    {
        c += ToyOffset1.Xyz() * (Vector3.One - c);
        c = PowPerChannel(c, ToyLevel1);
        c = Saturate(c, ToySaturation1);
        c += ToyOffset2.Xyz() * (Vector3.One - c);
        c = PowPerChannel(c, ToyLevel2);
        c = Saturate(c, ToySaturation2);
        c = Vector3.Clamp((c - new Vector3(0.5f)) * ToyContrast - new Vector3((1 - ToyBrightness) * 0.5f) + new Vector3(0.5f), Vector3.Zero, Vector3.One);
        return c * ToyMulColor.Xyz() * ToyMulColor.W;
    }

    private static Vector3 PowPerChannel(Vector3 c, Vector4 level) =>
        new(Pow(c.X, 1 / (level.X * level.W)), Pow(c.Y, 1 / (level.Y * level.W)), Pow(c.Z, 1 / (level.Z * level.W)));

    private static Vector3 Saturate(Vector3 c, float saturation)
    {
        float luma = Vector3.Dot(c, Luma);
        return new Vector3(luma) + saturation * (c - new Vector3(luma));
    }

    private static float Pow(float x, float y) => x <= 0 ? 0 : MathF.Pow(x, y);

    /// <summary>sead::hostio::curveHermit2D_: (x, y, tangent) points; tangents are per segment.</summary>
    private float Curve(int channel, float t)
    {
        if (Curves[channel] is not { } f)
            return t;
        int n = f.Length / 3;
        if (f[0] >= t)
            return f[1];
        if (f[3 * (n - 1)] <= t)
            return f[3 * (n - 1) + 1];
        for (int i = 0; i < n - 1; i++)
        {
            int j = 3 * i;
            if (f[j + 3] > t)
            {
                float x = (t - f[j]) / (f[j + 3] - f[j]);
                float x2 = x * x, x3 = x2 * x;
                return (2 * x3 - 3 * x2 + 1) * f[j + 1] + (-2 * x3 + 3 * x2) * f[j + 4] + (x3 - x2) * f[j + 5] + (x3 - 2 * x2 + x) * f[j + 2];
            }
        }
        return t;
    }
}

internal static class VectorExtensions
{
    public static Vector3 Xyz(this Vector4 v) => new(v.X, v.Y, v.Z);
}
