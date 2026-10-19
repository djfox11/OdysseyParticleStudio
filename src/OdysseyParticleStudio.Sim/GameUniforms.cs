using System.Numerics;
using EffectLibrary;
using EffectLibrary.EFT2;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.Sim;

/// <summary>
/// Builds the uniform-block contents the game's particle shaders read. Layouts come from reading the
/// translated shaders (PLAN.md §11); everything here is plain data, so it is testable without a GPU.
/// </summary>
public static class GameUniforms
{
    /// <summary>
    /// sysEmitterStaticUniformBlock: the emitter's raw EmitterData binary, with the fields the runtime fills in
    /// (they are zero in every SMO emitter): particle loop rates/randoms from ParticleData, and UVScale from the
    /// texture repeat setting.
    /// </summary>
    public static byte[] EmitterStatic(EmitterNode node)
    {
        int version = node.Set.Resource.VfxVersion;
        var copy = Clone(node.Data, version);
        var st = copy.EmitterStatic;
        var pd = copy.ParticleData;

        if (pd.LoopColor0) st.Color0LoopRate = pd.Color0LoopRate;
        if (pd.LoopAlpha0) st.Alpha0LoopRate = pd.Alpha0LoopRate;
        if (pd.LoopColor1) st.Color1LoopRate = pd.Color1LoopRate;
        if (pd.LoopAlpha1) st.Alpha1LoopRate = pd.Alpha1LoopRate;
        if (pd.ScaleLoop) st.ScaleLoopRate = pd.ScaleLoopRate;
        st.Color0LoopRandom = pd.LoopRandomColor0 ? 1 : 0;
        st.Alpha0LoopRandom = pd.LoopRandomAlpha0 ? 1 : 0;
        st.Color1LoopRandom = pd.LoopRandomColor1 ? 1 : 0;
        st.Alpha1LoopRandom = pd.LoopRandomAlpha1 ? 1 : 0;
        st.ScaleLoopRandom = pd.ScaleLoopRandom ? 1 : 0;

        // Constant colours/alphas live in ParticleColor, but the shaders read key 0 of the tables.
        var pc = copy.ParticleColor;
        if (pc.Color0Type == ColorType.Constant) SetKey0(st.Color0, pc.Color0R, pc.Color0G, pc.Color0B);
        if (pc.Color1Type == ColorType.Constant) SetKey0(st.Color1, pc.Color1R, pc.Color1G, pc.Color1B);
        if (pc.Alpha0Type == ColorType.Constant) SetKey0(st.Alpha0, pc.Alpha0, pc.Alpha0, pc.Alpha0);
        if (pc.Alpha1Type == ColorType.Constant) SetKey0(st.Alpha1, pc.Alpha1, pc.Alpha1, pc.Alpha1);
        PadKeys(st.Color0, st.NumColor0Keys);
        PadKeys(st.Alpha0, st.NumAlpha0Keys);
        PadKeys(st.Color1, st.NumColor1Keys);
        PadKeys(st.Alpha1, st.NumAlpha1Keys);
        PadKeys(st.ScaleAnim, st.NumScaleKeys);
        PadKeys(st.ParamAnim, st.NumParamKeys);

        // Rotation on disabled axes: SMO often leaves large randoms on axes it doesn't rotate (e.g. 2π on X/Y for
        // smoke that only spins about Z); the shaders apply every axis, so zero the disabled ones.
        if (!pd.IsRotateX) { st.RotateInitX = st.RotateInitRandX = st.RotateAddX = st.RotateAddRandX = 0; }
        if (!pd.IsRotateY) { st.RotateInitY = st.RotateInitRandY = st.RotateAddY = st.RotateAddRandY = 0; }
        if (pd.IsRotateZ == 0) { st.RotateInitZ = st.RotateInitRandZ = st.RotateAddZ = st.RotateAddRandZ = 0; }

        st.Flags1 |= RuntimeFlags(copy);

        SetUvScale(st.TexScrollAnim0, copy.TextureAnim0);
        SetUvScale(st.TexScrollAnim1, copy.TextureAnim1);
        SetUvScale(st.TexScrollAnim2, copy.TextureAnim2);
        return Serialize(copy, version);
    }

    /// <summary>
    /// The feature bits the runtime ORs into EmitterStatic.Flags1 (data[5].x), worked out from how the shaders
    /// test them: fluctuation wave (bits 0–2), texture pattern mode one-hot per texture (bits 4–15) and loop-random
    /// start (bits 25–27), random rotation direction per axis (bits 16–18), random U/V inversion per texture (bits 19–24).
    /// </summary>
    public static uint RuntimeFlags(EmitterData data)
    {
        // ParticleFlucInfo.IsWaveType holds the wave as a bit: 8 = cosine, 16 = sawtooth, 32 = rectangle.
        uint flags = (uint)(data.ParticleFluctuation.IsWaveType >> 3) & 7;

        var pd = data.ParticleData;
        if (pd.RotRevRandX) flags |= 0x10000;
        if (pd.RotRevRandY) flags |= 0x20000;
        if (pd.RotRevRandZ) flags |= 0x40000;

        TextureAnim[] anims = [data.TextureAnim0, data.TextureAnim1, data.TextureAnim2];
        for (int i = 0; i < anims.Length; i++)
        {
            var anim = anims[i];
            if (anim == null)
                continue;
            if (anim.PatternAnimType is >= 1 and <= 4) // fit-to-life, clamp, loop, random
                flags |= 1u << (4 + 4 * i + anim.PatternAnimType - 1);
            if (anim.IsPatAnimLoopRandom != 0) flags |= 0x2000000u << i;
            if (anim.InvRandU != 0) flags |= 0x80000u << (2 * i);
            if (anim.InvRandV != 0) flags |= 0x100000u << (2 * i);
        }
        return flags;
    }

    private static void SetKey0(AnimationKeyTable table, float x, float y, float z)
    {
        var key = table.Keys[0];
        key.X = x;
        key.Y = y;
        key.Z = z;
        key.Time = 0;
    }

    /// <summary>
    /// Some shaders evaluate all 8 keys, dividing by each key-time difference. The unused keys are stored as zeros
    /// at time 0, which gives 0 × (1/0): zero on the Switch GPU (its multiplies flush 0 × ∞ to 0) but NaN in
    /// OpenGL. Repeat the last key at strictly increasing times so every difference is finite and the curve holds
    /// its last value.
    /// </summary>
    public static void PadKeys(AnimationKeyTable table, uint count)
    {
        var keys = table.Keys;
        int used = (int)Math.Clamp(count, 1, (uint)keys.Length);
        for (int i = 1; i < keys.Length; i++)
        {
            var previous = keys[i - 1];
            if (i >= used)
            {
                keys[i].X = previous.X;
                keys[i].Y = previous.Y;
                keys[i].Z = previous.Z;
            }
            if (i >= used || keys[i].Time <= previous.Time)
                keys[i].Time = previous.Time + KeyTimeEpsilon;
        }
    }

    private const float KeyTimeEpsilon = 1f / 4096;

    private static void SetUvScale(TexScrollAnim scroll, TextureAnim anim)
    {
        if (scroll.UVScaleX == 0) scroll.UVScaleX = (anim.Repeat & 1) != 0 ? 2 : 1;
        if (scroll.UVScaleY == 0) scroll.UVScaleY = (anim.Repeat & 2) != 0 ? 2 : 1;
    }

    /// <summary>sysCustomShaderReservedUniformBlockParam: the emitter's CSDP custom shader parameters (9 floats in SMO).</summary>
    public static byte[] CustomShaderParameters(EmitterNode node) =>
        node.SubSections.FirstOrDefault(s => s.Magic == "CSDP")?.Section.Data ?? [];

    /// <summary>
    /// sysEmitterDynamicUniformBlock: emitter colours (0, 1), time (2.x; 2.w = one-frame look-ahead used for
    /// velocity directions), particle scale multipliers (3), and the emitter matrix rows (4–6 and 8–10).
    /// </summary>
    public static float[] EmitterDynamic(in EmitterState state, float frame)
    {
        var d = new float[12 * 4];
        Put(d, 0, state.Color0);
        Put(d, 1, state.Color1);
        Put(d, 2, new Vector4(frame, 0, 0, 1));
        Put(d, 3, Vector4.One);
        PutRows(d, 4, state.Transform);
        Put(d, 7, new Vector4(0, 0, 0, 1));
        PutRows(d, 8, state.Transform);
        return d;
    }

    /// <summary>
    /// sysViewUniformBlock: view (0–3), projection (4–7), view-projection (8–11), billboard basis (12–15),
    /// eye vector (16), eye position (17), (near, far, near·far, far − near) (18), viewport (19).
    /// Matrices are stored as rows of the column-vector form, i.e. transposed System.Numerics matrices.
    /// </summary>
    public static float[] View(Matrix4x4 view, Matrix4x4 projection, Vector3 eye, Vector3 right, Vector3 up, Vector3 forward,
                               float near, float far, int width, int height)
    {
        var d = new float[20 * 4];
        PutMatrix(d, 0, view);
        PutMatrix(d, 4, projection);
        PutMatrix(d, 8, view * projection);
        var back = -forward;
        Put(d, 12, new Vector4(right.X, up.X, back.X, 0));
        Put(d, 13, new Vector4(right.Y, up.Y, back.Y, 0));
        Put(d, 14, new Vector4(right.Z, up.Z, back.Z, 0));
        Put(d, 15, new Vector4(0, 0, 0, 1));
        Put(d, 16, new Vector4(back, 0));
        Put(d, 17, new Vector4(eye, 1));
        Put(d, 18, new Vector4(near, far, near * far, far - near));
        Put(d, 19, new Vector4(width, height, 1f / Math.Max(1, width), 1f / Math.Max(1, height)));
        return d;
    }

    /// <summary>
    /// SMO's scene block for effects (sysCustomShaderUniformBlock1), as al::EffectShaderHolder::updateShaderParam fills it:
    /// 1/exposure (0.x, so effects keep their brightness through the HDR compose), the directional light's colour (1)
    /// and travel direction in view space (2), the inverse view rows (3–5), and fog: enabled (9.y), colour and slope ×
    /// 0.001 (10), −start, max and height-fog enabled (11.xyz), height-fog colour and slope (12), its view-space start
    /// and max (13.xy). Without <paramref name="lighting"/>: exposure 1, a neutral key light, no fog.
    /// </summary>
    public static float[] Scene(Matrix4x4 view, SceneLighting? lighting)
    {
        var d = SceneDefaults();
        Matrix4x4.Invert(view, out var inverseView);
        PutRows(d, 3, inverseView);
        if (lighting is not { } l)
            return d;
        d[0] = 1 / MathF.Max(l.Exposure, 0.0001f);
        Put(d, 1, l.LightColor);
        var toward = Vector3.TransformNormal(-l.LightDirection, view);
        Put(d, 2, new Vector4(toward.LengthSquared() > 0 ? -Vector3.Normalize(toward) : Vector3.Zero, 0));
        if (l.Fog is { } fog)
        {
            d[9 * 4 + 1] = BitConverter.Int32BitsToSingle(1);
            Put(d, 10, new Vector4(fog.Color.X, fog.Color.Y, fog.Color.Z, fog.Slope * 0.001f));
            d[11 * 4] = -fog.Start;
            d[11 * 4 + 1] = fog.Max;
        }
        if (l.HeightFog is { } yFog)
        {
            d[11 * 4 + 2] = BitConverter.Int32BitsToSingle(1);
            Put(d, 12, new Vector4(yFog.Color.X, yFog.Color.Y, yFog.Color.Z, yFog.Slope * 0.001f));
            var axisY = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, view));
            d[13 * 4] = Vector3.Dot(axisY, Vector3.Transform(new Vector3(0, yFog.Start, 0), view));
            d[13 * 4 + 1] = yFog.Max;
        }
        return d;
    }

    /// <summary>Neutral scene block values (identity inverse view): see <see cref="Scene"/>.</summary>
    public static float[] SceneDefaults()
    {
        var d = new float[16 * 4];
        Put(d, 0, new Vector4(1, 0, 0, 0));
        Put(d, 1, new Vector4(1.0f, 0.97f, 0.92f, 0));
        Put(d, 2, new Vector4(Vector3.Normalize(new Vector3(-0.35f, -0.8f, -0.45f)), 0));
        Put(d, 3, new Vector4(1, 0, 0, 0));
        Put(d, 4, new Vector4(0, 1, 0, 0));
        Put(d, 5, new Vector4(0, 0, 1, 0));
        return d;
    }

    /// <summary>
    /// sysEmitterPluginUniformBlock for an area loop (layout from the vertex shaders' wrap code): position offset (0),
    /// edge-fade ratios fade/half-size (1, 0 = no fade), area→world rows (2–4) and translation (5), world→area rows
    /// (6–8) and translation (9), clip mode and height (10; 0 = no clip), half size (11).
    /// </summary>
    public static float[] AreaLoopPlugin(AreaLoop loop, Vector3 center)
    {
        var d = new float[12 * 4];
        var half = loop.HalfSize;
        var fade = loop.FadeDistance;
        Put(d, 1, new Vector4(fade.X > 0 ? fade.X / half.X : 0, fade.Y > 0 ? fade.Y / half.Y : 0, fade.Z > 0 ? fade.Z / half.Z : 0, 0));
        Put(d, 2, new Vector4(1, 0, 0, 0));
        Put(d, 3, new Vector4(0, 1, 0, 0));
        Put(d, 4, new Vector4(0, 0, 1, 0));
        Put(d, 5, new Vector4(center, 0));
        Put(d, 6, new Vector4(1, 0, 0, 0));
        Put(d, 7, new Vector4(0, 1, 0, 0));
        Put(d, 8, new Vector4(0, 0, 1, 0));
        Put(d, 9, new Vector4(-center, 0));
        Put(d, 11, new Vector4(half, 0));
        return d;
    }

    /// <summary>
    /// sysEmitterPluginUniformBlock for one stripe (layout from the stripe vertex shaders): the head particle's randoms
    /// (0), alpha and width at the stripe's start and end (1), the head's colour 0 and 1 without the emitter colour,
    /// which the shader multiplies in (2, 3), and (head age, point count, direction mode) (4).
    /// </summary>
    public static float[] StripePlugin(StripeSettings settings, Stripe stripe, Vector4 color0, Vector4 color1)
    {
        var d = new float[5 * 4];
        Put(d, 0, stripe.Head.Random);
        Put(d, 1, new Vector4(settings.AlphaStart, settings.AlphaEnd, settings.WidthStart, settings.WidthEnd));
        Put(d, 2, color0);
        Put(d, 3, color1);
        Put(d, 4, new Vector4(stripe.Head.Age, stripe.Points, settings.Mode, 0));
        return d;
    }

    /// <summary>HDRTranslate: the environment cubemap's alpha is decoded as exp2(log2(a)·x)·y; identity here.</summary>
    public static float[] HdrTranslate() => [1, 1, 0, 0];

    /// <summary>
    /// The translator's support buffer (std140): alpha_test @0, is_bgra[8] @16, viewport_inverse @144,
    /// viewport_size @160, frag_scale_count @176, render_scale[73] @192 (16-byte stride). All scales are 1.
    /// </summary>
    public static byte[] SupportBuffer(int width, int height)
    {
        var b = new byte[1392];
        void F(int offset, float v) => BitConverter.TryWriteBytes(b.AsSpan(offset), v);
        F(144, 2f / Math.Max(1, width)); F(148, 2f / Math.Max(1, height)); F(152, 1); F(156, 0);
        F(160, width); F(164, height); F(168, 1); F(172, 0);
        for (int i = 0; i < 73; i++)
            F(192 + i * 16, 1);
        return b;
    }

    /// <summary>The 3×4 rows of a transform in column-vector form (what sysEmtMat0..2Attr and the dynamic block hold).</summary>
    public static (Vector4 Row0, Vector4 Row1, Vector4 Row2) Rows(Matrix4x4 m) =>
        (new Vector4(m.M11, m.M21, m.M31, m.M41), new Vector4(m.M12, m.M22, m.M32, m.M42), new Vector4(m.M13, m.M23, m.M33, m.M43));

    private static void PutRows(float[] d, int row, Matrix4x4 m)
    {
        var (r0, r1, r2) = Rows(m);
        Put(d, row, r0);
        Put(d, row + 1, r1);
        Put(d, row + 2, r2);
    }

    private static void PutMatrix(float[] d, int row, Matrix4x4 m)
    {
        PutRows(d, row, m);
        Put(d, row + 3, new Vector4(m.M14, m.M24, m.M34, m.M44));
    }

    private static void Put(float[] d, int row, Vector4 v)
    {
        d[row * 4] = v.X; d[row * 4 + 1] = v.Y; d[row * 4 + 2] = v.Z; d[row * 4 + 3] = v.W;
    }

    private static EmitterData Clone(EmitterData data, int version)
    {
        var bytes = Serialize(data, version);
        using var reader = new BinaryReader(new MemoryStream(bytes));
        return PtclSerialize.Serialize(reader, new EmitterData(), version, 0);
    }

    private static byte[] Serialize(EmitterData data, int version)
    {
        using var ms = new MemoryStream();
        using (var writer = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            PtclSerialize.Deserialize(writer, data, version);
        return ms.ToArray();
    }
}

/// <summary>Fog for effects: colour, slope (as in the preset, before × 0.001), start (world distance or height) and maximum.</summary>
public readonly record struct SceneFog(Vector3 Color, float Slope, float Start, float Max);

/// <summary>
/// An area's lighting as effects see it (the scene block): exposure, the directional light (colour, and the direction it
/// travels in world space), and the distance and height fog, if any.
/// </summary>
public sealed record SceneLighting(float Exposure, Vector4 LightColor, Vector3 LightDirection, SceneFog? Fog, SceneFog? HeightFog);
