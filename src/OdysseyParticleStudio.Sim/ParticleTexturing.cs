using System.Numerics;
using EffectLibrary.EFT2;

namespace OdysseyParticleStudio.Sim;

/// <summary>
/// Per-particle texture coordinate transform for one sampler slot. For a quad corner (cx, cy) in [−0.5, 0.5]
/// (y up), rotated by <see cref="Rotation"/>: u = cx·A.X + B.X, v = −cy·A.Y + B.Y.
/// </summary>
public readonly record struct UvTransform(Vector2 A, Vector2 B, float Rotation)
{
    public static readonly UvTransform Identity = new(Vector2.One, new Vector2(0.5f), 0);

    public Vector2 Apply(Vector2 corner)
    {
        float c = MathF.Cos(Rotation), s = MathF.Sin(Rotation);
        var r = new Vector2(corner.X * c - corner.Y * s, corner.X * s + corner.Y * c);
        return new Vector2(r.X * A.X + B.X, -r.Y * A.Y + B.Y);
    }
}

/// <summary>
/// Texture pattern (flipbook) and UV scroll/scale/rotation animation, following the game's vertex shaders:
/// u = cx·(k + s − 1) + k·(0.5 + cell) − scroll, with k = repeat / UV divisions and s the texture scale.
/// UVScale is zero in every SMO emitter (filled at runtime), so k comes from the 1×1/2×1/1×2/2×2 repeat setting.
/// </summary>
public static class ParticleTexturing
{
    public enum PatternMode { None = 0, FitLife = 1, Clamp = 2, Loop = 3, Random = 4 }

    public static UvTransform Evaluate(EmitterDefinition def, in SimParticle p, int slot)
    {
        var d = def.Data;
        var (anim, pattern, scroll) = slot switch
        {
            0 => (d.TextureAnim0, d.EmitterStatic.TexPatternAnim0, d.EmitterStatic.TexScrollAnim0),
            1 => (d.TextureAnim1, d.EmitterStatic.TexPatternAnim1, d.EmitterStatic.TexScrollAnim1),
            _ => (d.TextureAnim2, d.EmitterStatic.TexPatternAnim2, d.EmitterStatic.TexScrollAnim2),
        };
        // The shader draws a different random channel per slot.
        float random = slot switch { 0 => p.Random.X, 1 => p.Random.Y, _ => p.Random.Z };
        float signedRandom = random * 2 - 1;

        var div = new Vector2(MathF.Max(1, scroll.UVDivX), MathF.Max(1, scroll.UVDivY));
        var repeat = new Vector2((anim.Repeat & 1) != 0 ? 2 : 1, (anim.Repeat & 2) != 0 ? 2 : 1);
        var k = repeat / div;

        var scale = new Vector2(scroll.ScaleX, scroll.ScaleY);
        if (scale == Vector2.Zero)
            scale = Vector2.One;
        if (anim.IsScale)
            scale += new Vector2(scroll.ScaleAddX, scroll.ScaleAddY) * p.Age + new Vector2(scroll.ScaleRandomX, scroll.ScaleRandomY) * signedRandom;

        var offset = new Vector2(scroll.ScrollX, scroll.ScrollY);
        if (anim.IsScroll)
            offset += new Vector2(scroll.ScrollAddX, scroll.ScrollAddY) * p.Age + new Vector2(scroll.ScrollRandomX, scroll.ScrollRandomY) * signedRandom;

        float rotation = scroll.Rotation;
        if (anim.IsRotate)
            rotation += scroll.RotationAdd * p.Age + scroll.RotationRandom * signedRandom;

        int cell = PatternCell((PatternMode)anim.PatternAnimType, pattern, anim.IsPatAnimLoopRandom != 0, p.Age, p.Life, p.Random.W);
        int cells = (int)(div.X * div.Y);
        cell = cells > 0 ? ((cell % cells) + cells) % cells : 0;
        var cellXY = new Vector2(cell % (int)div.X, cell / (int)div.X);

        var a = k + scale - Vector2.One;
        // Random per-particle flips (InvRandU/V) mirror the corner.
        if (anim.InvRandU != 0 && p.Random.Y > 0.5f) a.X = -a.X;
        if (anim.InvRandV != 0 && p.Random.Z > 0.5f) a.Y = -a.Y;
        var b = k * (new Vector2(0.5f) + cellXY) - offset;
        return new UvTransform(a, b, rotation);
    }

    /// <summary>Flipbook cell for a particle: the pattern step, mapped through the pattern table when it is used.</summary>
    public static int PatternCell(PatternMode mode, TexPatAnim pattern, bool loopRandom, float age, float life, float random)
    {
        int num = Math.Max(1, (int)pattern.Num);
        int step = mode switch
        {
            PatternMode.FitLife when !float.IsInfinity(life) && life > 0 => Math.Min(num - 1, (int)(age / life * num)),
            PatternMode.Clamp => Math.Min(num - 1, (int)(age / MathF.Max(1, pattern.Frequency))),
            PatternMode.Loop => ((int)(age / MathF.Max(1, pattern.Frequency)) + (loopRandom ? (int)(random * num) : 0)) % num,
            PatternMode.Random => (int)(random * (pattern.NumRandom > 0 ? pattern.NumRandom : num)),
            _ => 0,
        };
        if (mode == PatternMode.None)
            return 0;
        bool tableUsed = pattern.Table.Take(num).Any(v => v != 0);
        return tableUsed && step < pattern.Table.Length ? pattern.Table[step] : step;
    }
}
