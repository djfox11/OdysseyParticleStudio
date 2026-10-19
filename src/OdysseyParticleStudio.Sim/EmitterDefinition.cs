using System.Numerics;
using EffectLibrary;
using EffectLibrary.EFT2;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.Sim;

/// <summary>Emitter volume shapes (EmitterShapeInfo.VolumeType). Value 15 = Primitive is confirmed by SMO data.</summary>
public enum VolumeShape
{
    Point, Circle, CircleDiv, CircleFill, Sphere, SphereDiv, SphereDiv64, SphereFill,
    Cylinder, CylinderFill, Box, BoxFill, Line, LineDiv, Rectangle, Primitive,
}

/// <summary>
/// EmitterInfo.CalcType. In SMO, exactly the 905 type-2 emitters have a compute shader (905 compute variations),
/// only types 0 and 2 have fields (mostly type 2), and type 1 is evaluated analytically in the vertex shader.
/// </summary>
public enum CalcMode { Cpu = 0, GpuVertex = 1, GpuCompute = 2 }

/// <summary>EmitterInfo.FollowType: how particles follow the emitter after emission.</summary>
public enum FollowMode { All = 0, None = 1, PositionOnly = 2 }

/// <summary>What an EA** emitter animation drives (identified by correlating key values with emitter fields in SMO).</summary>
public enum EmitterAnimRole
{
    EmitterColor0, EmitterAlpha0, EmitterColor1, EmitterAlpha1,
    EmissionRate, EmitterTranslation, EmitterRotationDegrees, EmitterScale, ShapeScale,
    ParticleScale, ParticleLife, OmniVelocity, DirectionalVelocity, Gravity,
}

/// <summary>
/// An emitter's parameters converted from raw <see cref="EmitterData"/> into simulation units:
/// int fields that EffectLibrary declares as float are reinterpreted, percentages become ratios,
/// and EA** animations are mapped to their roles.
/// </summary>
public sealed class EmitterDefinition
{
    private static readonly Dictionary<string, EmitterAnimRole> AnimRoles = new()
    {
        ["EAC0"] = EmitterAnimRole.EmitterColor0,
        ["EAA0"] = EmitterAnimRole.EmitterAlpha0,
        ["EAC1"] = EmitterAnimRole.EmitterColor1,
        ["EAA1"] = EmitterAnimRole.EmitterAlpha1,
        ["EATR"] = EmitterAnimRole.EmissionRate,
        ["EAET"] = EmitterAnimRole.EmitterTranslation,
        ["EAER"] = EmitterAnimRole.EmitterRotationDegrees,
        ["EAES"] = EmitterAnimRole.EmitterScale,
        ["EASS"] = EmitterAnimRole.ShapeScale,
        ["EASL"] = EmitterAnimRole.ParticleScale,
        ["EAPL"] = EmitterAnimRole.ParticleLife,
        ["EAOV"] = EmitterAnimRole.OmniVelocity,
        ["EADV"] = EmitterAnimRole.DirectionalVelocity,
        ["EAGV"] = EmitterAnimRole.Gravity,
    };

    private static readonly int[] SphereDivisionTable = [2, 3, 4, 6, 8, 12, 20, 32];

    public EmitterNode Node { get; }
    public EmitterData Data => Node.Data;
    public string Name => Node.Name;

    // Emission
    public bool IsFinite { get; private set; }
    public int StartFrame { get; private set; }
    public int EmitDuration { get; private set; }
    public int IntervalPeriod { get; }
    public int IntervalRandom { get; }
    public float Rate { get; }
    public float RateRandom { get; }
    public float PositionRandom { get; }

    // Particle
    public float Life { get; }
    public float LifeRandom { get; }
    public bool InfiniteLife { get; }
    public Vector3 Scale { get; }
    public Vector3 ScaleRandom { get; }
    public float MomentumRandom { get; }

    // Velocity & forces
    public float OmniVelocity { get; }
    public Vector3 DirectionalDir { get; }
    public float DirectionalVelocity { get; }
    public float DiffusionAngle { get; }
    public float XZDiffusion { get; }
    public Vector3 Diffusion { get; }
    public float VelocityRandom { get; }
    public float EmitterVelocityInherit { get; }
    public Vector3 Gravity { get; }
    public bool WorldGravity { get; }
    public float AirResistance { get; }

    // Rotation (radians)
    public Vector3 RotateInit { get; }
    public Vector3 RotateInitRandom { get; }
    public Vector3 RotateAdd { get; }
    public Vector3 RotateAddRandom { get; }
    public float RotateResistance { get; }
    public Vector3 RotateAxisMask { get; }
    public (bool X, bool Y, bool Z) RotateReverseRandom { get; }

    // Volume
    public VolumeShape Shape { get; }
    public Vector3 VolumeRadius { get; }
    public Vector3 VolumeFormScale { get; }
    public float SweepStart { get; }
    public float SweepLongitude { get; }
    public float SweepLatitude { get; }
    public bool SweepStartRandom { get; }
    public float CaliberRatio { get; }
    public int DivideCount { get; }
    public int DivideCountRandom { get; }
    public float LineLength { get; }
    public float LineCenter { get; }
    public float SurfacePositionRandom { get; }
    public int LatitudeAxis { get; }
    public PrimitiveMesh? VolumeMesh { get; }
    public bool PrimitiveRandomVertex { get; }

    // Emitter transform & colour
    public Vector3 Translation { get; }
    public Vector3 TranslationRandom { get; }
    public Vector3 Rotation { get; }
    public Vector3 RotationRandom { get; }
    public Vector3 EmitterScale { get; }
    public Vector4 EmitterColor0 { get; }
    public Vector4 EmitterColor1 { get; }

    public CalcMode Calc { get; }
    public FollowMode Follow { get; }
    public uint FixedSeed { get; }
    public bool UsesFixedSeed { get; }

    public IReadOnlyDictionary<EmitterAnimRole, EmitterCurve> Animations { get; }

    /// <summary>Per-particle fields, stepped frame by frame on top of the closed-form motion.</summary>
    public IReadOnlyList<ParticleField> Fields { get; }

    /// <summary>EP04: particles wrap within a box around the emitter.</summary>
    public AreaLoop? AreaLoop { get; }

    /// <summary>EP01–EP03: particles are drawn as ribbons through their history (or, for EP01, through each other).</summary>
    public StripeSettings? Stripe { get; }

    /// <summary>Features present on this emitter that the simulation does not model yet.</summary>
    public IReadOnlyList<string> Limitations { get; }

    /// <summary>Longest a particle can live, used to bound which emission events can still have live particles.</summary>
    public float MaxLife { get; }

    public EmitterDefinition(EmitterNode node)
    {
        Node = node;
        var d = node.Data;
        var e = d.Emission;
        var pd = d.ParticleData;
        var st = d.EmitterStatic;
        var v = d.ParticleVelocity;
        var shape = d.ShapeInfo;
        var info = d.EmitterInfo;

        // Emission. "isOneTime" marks finite emission over [Start, Start + Duration); continuous emitters ignore
        // Duration (2,102 of SMO's continuous emitters leave it at 1). The interval is stored as period − 1.
        IsFinite = e.isOneTime;
        StartFrame = (int)Math.Min(e.Start, int.MaxValue);
        EmitDuration = (int)Math.Clamp(e.Duration, 1, int.MaxValue);
        IntervalPeriod = Math.Max(1, e.Interval + 1);
        IntervalRandom = Math.Max(0, AsInt(e.IntervalRandom));
        Rate = MathF.Max(0, e.Rate);
        RateRandom = MathF.Max(0, AsInt(e.RateRandom)) / 100f;
        PositionRandom = e.PositionRandom;

        // Particle. Random values are percentages (always ≤ 100 in SMO; LifeRandom often exceeds Life).
        InfiniteLife = pd.InfiniteLife;
        Life = MathF.Max(1, pd.Life);
        LifeRandom = Math.Clamp(pd.LifeRandom / 100f, 0, 1);
        Scale = new Vector3(d.ParticleScale.ScaleX, d.ParticleScale.ScaleY, d.ParticleScale.ScaleZ);
        ScaleRandom = new Vector3(
            Math.Clamp(d.ParticleScale.ScaleRandomX / 100f, 0, 1),
            Math.Clamp(d.ParticleScale.ScaleRandomY / 100f, 0, 1),
            Math.Clamp(d.ParticleScale.ScaleRandomZ / 100f, 0, 1));
        MomentumRandom = pd.MomentumRandom;

        OmniVelocity = v.AllDirection;
        var dir = new Vector3(v.DesignatedDirX, v.DesignatedDirY, v.DesignatedDirZ);
        DirectionalDir = dir.LengthSquared() > 0 ? Vector3.Normalize(dir) : Vector3.UnitY;
        DirectionalVelocity = v.DesignatedDirScale;
        DiffusionAngle = v.DiffusionDirAngle * MathF.PI / 180f;
        XZDiffusion = v.XZDiffusion;
        Diffusion = new Vector3(v.DiffusionX, v.DiffusionY, v.DiffusionZ);
        VelocityRandom = Math.Clamp(v.VelRandom / 100f, 0, 1);
        EmitterVelocityInherit = v.EmVelInherit;
        Gravity = new Vector3(st.GravityDirX, st.GravityDirY, st.GravityDirZ) * st.GravityScale;
        WorldGravity = e.IsWorldGravity;
        AirResistance = st.AirRes;

        RotateAxisMask = new Vector3(pd.IsRotateX ? 1 : 0, pd.IsRotateY ? 1 : 0, pd.IsRotateZ != 0 ? 1 : 0);
        RotateInit = new Vector3(st.RotateInitX, st.RotateInitY, st.RotateInitZ);
        RotateInitRandom = new Vector3(st.RotateInitRandX, st.RotateInitRandY, st.RotateInitRandZ);
        RotateAdd = new Vector3(st.RotateAddX, st.RotateAddY, st.RotateAddZ);
        RotateAddRandom = new Vector3(st.RotateAddRandX, st.RotateAddRandY, st.RotateAddRandZ);
        RotateResistance = st.RotateRegist;
        RotateReverseRandom = (pd.RotRevRandX, pd.RotRevRandY, pd.RotRevRandZ);

        Shape = shape.VolumeType <= (byte)VolumeShape.Primitive ? (VolumeShape)shape.VolumeType : VolumeShape.Point;
        VolumeRadius = new Vector3(shape.VolumeRadiusX, shape.VolumeRadiusY, shape.VolumeRadiusZ);
        VolumeFormScale = new Vector3(shape.VolumeFormScaleX, shape.VolumeFormScaleY, shape.VolumeFormScaleZ);
        SweepStart = shape.SweepStart;
        SweepLongitude = shape.SweepLongitude;
        SweepLatitude = shape.SweepLatitude;
        SweepStartRandom = shape.SweepStartRandom != 0;
        CaliberRatio = Math.Clamp(shape.CaliberRatio, 0, 1);
        // Direction counts: SphereDiv64 stores its count directly (4..64 in SMO); SphereDiv stores an index (1..7)
        // into a fixed table, assumed to be polyhedron vertex counts; circles and lines use their divide fields.
        (DivideCount, DivideCountRandom) = Shape switch
        {
            VolumeShape.SphereDiv64 => (Math.Max(1, (int)shape.VolumeTblIndex64), 0),
            VolumeShape.SphereDiv => (SphereDivisionTable[Math.Min(shape.VolumeTblIndex, SphereDivisionTable.Length - 1)], 0),
            VolumeShape.LineDiv => (Math.Max(1, shape.NumDivideLine), Math.Max(0, shape.NumDivideLineRandom)),
            _ => (Math.Max(1, shape.NumDivideCircle), Math.Max(0, shape.NumDivideCircleRandom)),
        };
        LineLength = shape.LineLength;
        LineCenter = shape.LineCenter;
        SurfacePositionRandom = shape.VolumeSurfacePosRand;
        LatitudeAxis = shape.VolumeLatitudeDir;
        PrimitiveRandomVertex = shape.PrimEmitType != 0;
        if (Shape == VolumeShape.Primitive)
        {
            try { VolumeMesh = node.VolumePrimitive?.GetMesh(); }
            catch (Exception) { VolumeMesh = null; }
        }

        Translation = new Vector3(info.TransX, info.TransY, info.TransZ);
        TranslationRandom = new Vector3(info.TransRandX, info.TransRandY, info.TransRandZ);
        Rotation = new Vector3(info.RotateX, info.RotateY, info.RotateZ);
        RotationRandom = new Vector3(info.RotateRandX, info.RotateRandY, info.RotateRandZ);
        EmitterScale = new Vector3(info.ScaleX, info.ScaleY, info.ScaleZ);
        EmitterColor0 = new Vector4(info.Color0R, info.Color0G, info.Color0B, info.Color0A);
        EmitterColor1 = new Vector4(info.Color1R, info.Color1G, info.Color1B, info.Color1A);

        Calc = info.CalcType <= 2 ? (CalcMode)info.CalcType : CalcMode.Cpu;
        Follow = info.FollowType <= 2 ? (FollowMode)info.FollowType : FollowMode.All;
        UsesFixedSeed = info.RandomSeedType == 1;
        FixedSeed = info.RandomSeed;

        var anims = new Dictionary<EmitterAnimRole, EmitterCurve>();
        var limitations = new List<string>();
        var fields = new List<ParticleField>();
        AreaLoop? loop = null;
        StripeSettings? stripeSettings = null;
        foreach (var sub in node.SubSections)
        {
            if (sub.Section is EmitterAnimation animation && AnimRoles.TryGetValue(sub.Magic, out var role))
            {
                if (EmitterCurve.From(animation) is { } curve)
                    anims[role] = curve;
            }
            else
            {
                switch (sub.Description.Category)
                {
                    case SectionCategory.Field when sub.Section.Data is { } data && ParticleField.Parse(sub.Magic, data) is { } field:
                        fields.Add(field);
                        break;
                    case SectionCategory.Field:
                        limitations.Add($"Field {sub.Magic} ({sub.Description.DisplayName}) is not simulated yet");
                        break;
                    case SectionCategory.Plugin when sub.Magic == "EP04" && AreaLoop.Parse(sub.Section.Data) is { } areaLoop:
                        loop = areaLoop;
                        break;
                    case SectionCategory.Plugin when StripeSettings.Parse(sub.Magic, sub.Section.Data) is { } stripe:
                        stripeSettings = stripe;
                        break;
                    case SectionCategory.Plugin:
                        limitations.Add($"Plugin {sub.Magic} ({sub.Description.DisplayName}) is not simulated yet");
                        break;
                }
            }
        }
        Animations = anims;
        Fields = fields;
        AreaLoop = loop;
        Stripe = stripeSettings;
        if (node.Children.Any(c => c.Children.Count > 0))
            limitations.Add("Grandchild emitters are not simulated");
        if (Shape == VolumeShape.Primitive && VolumeMesh == null)
            limitations.Add("Primitive volume mesh could not be read; emitting from the origin");
        if (e.IsEmitDistEnabled)
            limitations.Add("Distance-based emission is not simulated (emitter is static in the preview)");
        Limitations = limitations;

        float baseLife = anims.TryGetValue(EmitterAnimRole.ParticleLife, out var lifeCurve)
            ? MathF.Max(Life, MaxCurveX(lifeCurve))
            : Life;
        MaxLife = InfiniteLife ? float.PositiveInfinity : baseLife;
    }

    /// <summary>The emitter has particles to emit at all (rate &gt; 0 or a rate animation).</summary>
    /// <summary>
    /// A copy that emits only within [<paramref name="start"/>, start + <paramref name="duration"/>) — a child emitter's
    /// window within its parent particle's life — or from <paramref name="start"/> on when duration is null.
    /// </summary>
    public EmitterDefinition WithEmissionWindow(int start, int? duration)
    {
        var copy = (EmitterDefinition)MemberwiseClone();
        copy.StartFrame = Math.Max(0, start);
        copy.IsFinite = duration != null;
        copy.EmitDuration = Math.Max(1, duration ?? 1);
        return copy;
    }

    public bool Emits => Rate > 0 || Animations.ContainsKey(EmitterAnimRole.EmissionRate);

    /// <summary>Frame at which emission stops, or null for continuous emitters.</summary>
    public float? EmissionEnd => IsFinite ? StartFrame + EmitDuration : null;

    public float RateAt(float frame) =>
        Animations.TryGetValue(EmitterAnimRole.EmissionRate, out var c) ? MathF.Max(0, c.Evaluate(frame).X) : Rate;

    private static float MaxCurveX(EmitterCurve curve)
    {
        float max = 0;
        for (float t = 0; t <= curve.Length + 1; t += MathF.Max(1, curve.Length / 32))
            max = MathF.Max(max, curve.Evaluate(t).X);
        return max;
    }

    /// <summary>EffectLibrary declares some int fields as float; recover the integer from the bits.</summary>
    internal static int AsInt(float value) => BitConverter.SingleToInt32Bits(value);
}
