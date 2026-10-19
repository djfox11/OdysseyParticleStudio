using BfresLibrary;

namespace OdysseyParticleStudio.Models;

public enum CurveInterpolation { Cubic, Linear, Step }

/// <summary>
/// One animated channel (nn::g3d AnimCurve) with scale and offset already applied. Cubic and linear curves store, per
/// key, the coefficients of the segment that starts there: value(t) = c0 + c1·t + c2·t² + c3·t³ with t ∈ [0, 1] across
/// the segment. Step curves hold one value per key (bools as 0/1).
/// </summary>
public sealed class AnimationCurve
{
    /// <summary>Byte offset of the animated value in the target's data block (which component it drives).</summary>
    public required int Target { get; init; }
    public required CurveInterpolation Interpolation { get; init; }
    public required float[] Frames { get; init; }

    /// <summary>Four coefficients per key (cubic/linear; linear uses two), or one value per key in slot 0 (step).</summary>
    public required float[] Coefficients { get; init; }

    public float Evaluate(float frame)
    {
        var frames = Frames;
        if (frames.Length == 0)
            return 0;
        if (frame <= frames[0])
            return Coefficients[0];

        // From the last key on, hold its value (its c0; the segment it starts never runs).
        int last = frames.Length - 1;
        if (frame >= frames[last])
            return Coefficients[last * 4];

        // Last key whose frame is <= the requested frame.
        int index = Array.BinarySearch(frames, frame);
        if (index < 0)
            index = ~index - 1;

        if (Interpolation == CurveInterpolation.Step)
            return Coefficients[index * 4];

        float span = frames[index + 1] - frames[index];
        float t = span > 0 ? (frame - frames[index]) / span : 0;
        int c = index * 4;
        return Interpolation == CurveInterpolation.Linear
            ? Coefficients[c] + Coefficients[c + 1] * t
            : Coefficients[c] + t * (Coefficients[c + 1] + t * (Coefficients[c + 2] + t * Coefficients[c + 3]));
    }

    /// <summary>Converts a BfresLibrary curve. Baked curves are not used by SMO's animations and are rejected.</summary>
    public static AnimationCurve FromBfres(AnimCurve curve)
    {
        int count = curve.Frames.Length;
        var coefficients = new float[count * 4];
        float scale = curve.Scale != 0 ? curve.Scale : 1;
        CurveInterpolation interpolation;
        switch (curve.CurveType)
        {
            case AnimCurveType.Cubic:
            case AnimCurveType.Linear:
            {
                interpolation = curve.CurveType == AnimCurveType.Cubic ? CurveInterpolation.Cubic : CurveInterpolation.Linear;
                int components = interpolation == CurveInterpolation.Cubic ? 4 : 2;
                float offset = curve.Offset.Single;
                for (int i = 0; i < count; i++)
                {
                    for (int k = 0; k < components; k++)
                        coefficients[i * 4 + k] = curve.Keys[i, k] * scale;
                    coefficients[i * 4] += offset; // the offset only shifts the constant term
                }
                break;
            }
            case AnimCurveType.StepBool:
                interpolation = CurveInterpolation.Step;
                for (int i = 0; i < count; i++)
                    coefficients[i * 4] = curve.KeyStepBoolData[i] ? 1 : 0;
                break;
            case AnimCurveType.StepInt:
                interpolation = CurveInterpolation.Step;
                for (int i = 0; i < count; i++)
                    coefficients[i * 4] = curve.Keys[i, 0] + curve.Offset.Int32;
                break;
            default:
                throw new NotSupportedException($"Animation curve type {curve.CurveType} is not supported.");
        }

        return new AnimationCurve
        {
            Target = (int)curve.AnimDataOffset,
            Interpolation = interpolation,
            Frames = curve.Frames.ToArray(),
            Coefficients = coefficients,
        };
    }
}
