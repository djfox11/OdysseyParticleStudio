using System.Numerics;
using System.Runtime.InteropServices;
using BfresLibrary;
using ShaderLibrary;

namespace OdysseyParticleStudio.Smo.Actors;

/// <summary>
/// Contents of alRenderMaterial's uniform blocks for the preview, laid out as Cafe Shader Studio fills them. Matrices are
/// stored as rows of the column-vector form (System.Numerics matrices transposed), 3 or 4 vec4 rows each.
/// </summary>
public static class MaterialUniforms
{
    /// <summary>The key light CSS uses, towards the light (CSS writes it to cMdlEnvView[21] as is, i.e. in view space).</summary>
    public static readonly Vector3 CssLightDirection = new(0.3811009f, 0.5090417f, 0.7717764f);

    /// <summary>
    /// cMdlEnvView, laid out as alDeclareMdlEnvView.glsl declares it and filled as al::SimpleModelEnv::updateEnv does: view
    /// (0–2), inverse view (3–5), projection·view (6–9), its inverse (10–12), inverse projection (13–16), inverse
    /// projection·view without translation (17–19), (cInvExposure, uIrradianceScale = 1) (20), cDirLightViewDirFetchPos (21:
    /// the direction towards the light in view space, and the U at which to read the directional-light colour map, 1),
    /// (near, far, far − near, 1/(far − near)) (22), cTanFovyHalf (tan·aspect, −tan) and cScrProjOffset (23), screen size and
    /// its inverse (24), camera position (25).
    /// </summary>
    /// <param name="lightToward">World-space direction towards the light; null keeps CSS's light, which it passes in view space.</param>
    public static byte[] EnvView(Matrix4x4 view, Matrix4x4 projection, Vector3? lightToward = null, float near = 1, float far = 100000,
        Vector2 screenSize = default, float invExposure = 1)
    {
        var floats = new float[4800 / 4];
        Matrix4x4.Invert(view, out var viewInverse);
        var viewProjection = view * projection;
        Matrix4x4.Invert(viewProjection, out var viewProjectionInverse);
        Matrix4x4.Invert(projection, out var projectionInverse);
        var noTranslation = viewProjectionInverse with { M41 = 0, M42 = 0, M43 = 0 };

        int row = 0;
        void Rows(Matrix4x4 m, int count)
        {
            for (int r = 0; r < count; r++, row++)
            {
                floats[row * 4] = r switch { 0 => m.M11, 1 => m.M12, 2 => m.M13, _ => m.M14 };
                floats[row * 4 + 1] = r switch { 0 => m.M21, 1 => m.M22, 2 => m.M23, _ => m.M24 };
                floats[row * 4 + 2] = r switch { 0 => m.M31, 1 => m.M32, 2 => m.M33, _ => m.M34 };
                floats[row * 4 + 3] = r switch { 0 => m.M41, 1 => m.M42, 2 => m.M43, _ => m.M44 };
            }
        }
        Rows(view, 3);
        Rows(viewInverse, 3);
        Rows(viewProjection, 4);
        Rows(viewProjectionInverse, 3);
        Rows(projectionInverse, 4);
        Rows(noTranslation, 3);
        floats[20 * 4] = invExposure;
        floats[20 * 4 + 1] = 1; // uIrradianceScale
        var light = lightToward is { } toward ? Vector3.Normalize(Vector3.TransformNormal(toward, view)) : CssLightDirection;
        floats[21 * 4] = light.X;
        floats[21 * 4 + 1] = light.Y;
        floats[21 * 4 + 2] = light.Z;
        floats[21 * 4 + 3] = 1; // al::DirectionalLightKeeper::getTextureFetchPos
        floats[22 * 4] = near;
        floats[22 * 4 + 1] = far;
        floats[22 * 4 + 2] = far - near;
        floats[22 * 4 + 3] = 1 / (far - near);
        float tanX = projection.M11 != 0 ? 1 / projection.M11 : 1, tanY = projection.M22 != 0 ? 1 / projection.M22 : 1;
        floats[23 * 4] = tanX;
        floats[23 * 4 + 1] = -tanY;
        if (screenSize.X > 0 && screenSize.Y > 0)
        {
            floats[24 * 4] = screenSize.X;
            floats[24 * 4 + 1] = screenSize.Y;
            floats[24 * 4 + 2] = 1 / screenSize.X;
            floats[24 * 4 + 3] = 1 / screenSize.Y;
        }
        floats[25 * 4] = viewInverse.M41;
        floats[25 * 4 + 1] = viewInverse.M42;
        floats[25 * 4 + 2] = viewInverse.M43;
        return MemoryMarshal.AsBytes(floats.AsSpan()).ToArray();
    }

    /// <summary>cMat: each material parameter written at its uniform's offset (offsets are stored one-based).</summary>
    public static byte[] Material(Material material, BfshaUniformBlock block)
    {
        // As nn::g3d initialises a material block: the shader's default values, then the material's own parameters.
        var data = new byte[Math.Max((int)block.Size, 16)];
        block.DefaultBuffer?.AsSpan(0, Math.Min(block.DefaultBuffer.Length, data.Length)).CopyTo(data);
        var span = data.AsSpan();
        for (int i = 0; i < block.Uniforms.Count; i++)
        {
            string name = block.Uniforms.GetKey(i);
            int offset = block.Uniforms[i].DataOffset - 1;
            if (offset < 0 || !material.ShaderParams.TryGetValue(name, out var param))
                continue;
            float[] values = param.DataValue switch
            {
                TexSrt srt when param.Type == ShaderParamType.TexSrtEx => TexSrt3x4(srt),
                TexSrt srt => TexSrt2x3(srt),
                Srt2D srt => Srt(srt),
                float f => [f],
                float[] fs => fs,
                int n => [BitConverter.Int32BitsToSingle(n)],
                int[] ns => ns.Select(BitConverter.Int32BitsToSingle).ToArray(),
                uint u => [BitConverter.UInt32BitsToSingle(u)],
                uint[] us => us.Select(BitConverter.UInt32BitsToSingle).ToArray(),
                bool b => [BitConverter.Int32BitsToSingle(b ? 1 : 0)],
                bool[] bs => bs.Select(b => BitConverter.Int32BitsToSingle(b ? 1 : 0)).ToArray(),
                _ => [],
            };
            for (int k = 0; k < values.Length && offset + k * 4 + 4 <= data.Length; k++)
                BitConverter.TryWriteBytes(span[(offset + k * 4)..], values[k]);
        }
        return data;
    }

    /// <summary>
    /// skel (MdlMtx): one 3×4 matrix per matrix-palette entry (Skeleton.MatrixToBoneList): smooth-skinning entries come
    /// first and take InverseBind·World, rigid ones take World (rigid vertices are stored in their bone's space).
    /// </summary>
    public static float[] SkeletonPalette(IList<ushort> matrixToBone, int smoothCount, Matrix4x4[] boneWorld, Matrix4x4[] inverseBind, Matrix4x4 modelWorld)
    {
        const int MaxMatrices = 192; // 9216 bytes / 48
        var data = new float[MaxMatrices * 12];
        for (int m = 0; m < Math.Min(matrixToBone.Count, MaxMatrices); m++)
        {
            int bone = matrixToBone[m];
            if (bone >= boneWorld.Length)
                continue;
            var matrix = (m < smoothCount ? inverseBind[bone] * boneWorld[bone] : boneWorld[bone]) * modelWorld;
            PutRows(data, m * 12, matrix);
        }
        return data;
    }

    /// <summary>shape (Shp): the shape's bone matrix (unskinned vertices) and its skin count.</summary>
    public static float[] Shape(Matrix4x4 boneWorld, int skinCount)
    {
        var data = new float[16];
        PutRows(data, 0, boneWorld);
        data[12] = BitConverter.Int32BitsToSingle(skinCount);
        return data;
    }

    /// <summary>cModelAdditionalInfo: (1, 1, 0.5, 0.5) and seven identity matrices.</summary>
    public static float[] AdditionalInfo()
    {
        var data = new float[4 + 7 * 16];
        data[0] = 1; data[1] = 1; data[2] = 0.5f; data[3] = 0.5f;
        for (int i = 0; i < 7; i++)
            for (int d = 0; d < 4; d++)
                data[4 + i * 16 + d * 5] = 1;
        return data;
    }

    /// <summary>cHdrTranslate: the environment cube's alpha-encoded HDR scale (power 4, range 1024, as CSS sets for its cubemap).</summary>
    public static float[] HdrTranslate() => [4, 1024, 0, 0];

    private static void PutRows(float[] data, int offset, Matrix4x4 m)
    {
        data[offset] = m.M11; data[offset + 1] = m.M21; data[offset + 2] = m.M31; data[offset + 3] = m.M41;
        data[offset + 4] = m.M12; data[offset + 5] = m.M22; data[offset + 6] = m.M32; data[offset + 7] = m.M42;
        data[offset + 8] = m.M13; data[offset + 9] = m.M23; data[offset + 10] = m.M33; data[offset + 11] = m.M43;
    }

    /// <summary>Texture SRT as a 2×3 matrix (with padding), per mode, as nn::g3d computes it.</summary>
    public static float[] TexSrt2x3(TexSrt srt)
    {
        var s = srt.Scaling;
        var t = srt.Translation;
        float cos = MathF.Cos(srt.Rotation), sin = MathF.Sin(srt.Rotation);
        float xc = s.X * cos, xs = s.X * sin, yc = s.Y * cos, ys = s.Y * sin;
        return srt.Mode switch
        {
            TexSrtMode.Mode3dsMax =>
            [
                xc, -ys, xs, yc,
                -xc * (t.X + 0.5f) + xs * (t.Y - 0.5f) + 0.5f, ys * (t.X + 0.5f) + yc * (t.Y - 0.5f) + 0.5f, 0, 0,
            ],
            TexSrtMode.ModeSoftimage =>
            [
                xc, ys, -xs, yc,
                xs - xc * t.X - xs * t.Y, -yc - ys * t.X + yc * t.Y + 1, 0, 0,
            ],
            _ => // Maya
            [
                xc, -ys, xs, yc,
                -0.5f * (xc + xs - s.X) - s.X * t.X, -0.5f * (yc - ys + s.Y) + s.Y * t.Y + 1, 0, 0,
            ],
        };
    }

    private static float[] TexSrt3x4(TexSrt srt)
    {
        var m = TexSrt2x3(srt);
        return [m[0], m[2], m[4], 0, m[1], m[3], m[5], 0, 0, 0, 1, 0];
    }

    private static float[] Srt(Srt2D srt)
    {
        float cos = MathF.Cos(srt.Rotation), sin = MathF.Sin(srt.Rotation);
        return [srt.Scaling.X * cos, srt.Scaling.X * sin, -srt.Scaling.Y * sin, srt.Scaling.Y * cos, srt.Translation.X, srt.Translation.Y, 0, 0];
    }
}
