using System.Numerics;
using BfresLibrary;

namespace OdysseyParticleStudio.Models;

/// <summary>One bone's channels in a skeletal animation.</summary>
public sealed class BoneTrack
{
    // Byte offsets in nn::g3d's BoneAnimData block: flags, scale (0x4), translate (0x10), rotate (0x20).
    private const int ScaleX = 0x4, TranslateX = 0x10, RotateX = 0x20;

    public required string BoneName { get; init; }

    /// <summary>Base values; components without a base value keep the bone's bind pose.</summary>
    public Vector3? BaseScale { get; init; }
    public Vector4? BaseRotation { get; init; }
    public Vector3? BaseTranslation { get; init; }

    public required IReadOnlyList<AnimationCurve> Curves { get; init; }
    public bool SegmentScaleCompensate { get; init; }

    /// <summary>The bone's local transform at <paramref name="frame"/>.</summary>
    public BoneTransform Evaluate(float frame, BoneTransform bind, bool quaternion)
    {
        var scale = BaseScale ?? bind.Scale;
        var translation = BaseTranslation ?? bind.Translation;
        Vector4? rotation = BaseRotation;
        foreach (var curve in Curves)
        {
            int target = curve.Target;
            float value = curve.Evaluate(frame);
            if (target >= RotateX)
            {
                var r = rotation ?? (quaternion ? AsVector(bind.Rotation) : Vector4.Zero);
                int component = (target - RotateX) / 4;
                rotation = component switch
                {
                    0 => r with { X = value },
                    1 => r with { Y = value },
                    2 => r with { Z = value },
                    _ => r with { W = value },
                };
            }
            else if (target >= TranslateX)
                translation = Set(translation, (target - TranslateX) / 4, value);
            else if (target >= ScaleX)
                scale = Set(scale, (target - ScaleX) / 4, value);
        }

        return new BoneTransform
        {
            Scale = scale,
            Translation = translation,
            Rotation = rotation is not { } rot ? bind.Rotation
                : quaternion ? Quaternion.Normalize(new Quaternion(rot.X, rot.Y, rot.Z, rot.W))
                : BoneTransform.FromEulerXyz(new Vector3(rot.X, rot.Y, rot.Z)),
        };
    }

    private static Vector4 AsVector(Quaternion q) => new(q.X, q.Y, q.Z, q.W);

    private static Vector3 Set(Vector3 v, int component, float value) => component switch
    {
        0 => v with { X = value },
        1 => v with { Y = value },
        _ => v with { Z = value },
    };
}

/// <summary>A skeletal animation (FSKA), bound to bones by name.</summary>
public sealed class SkeletalAnimation
{
    public required string Name { get; init; }
    public required int FrameCount { get; init; }
    public required bool Loop { get; init; }
    public required bool Quaternion { get; init; }
    public required IReadOnlyList<BoneTrack> Tracks { get; init; }

    public static SkeletalAnimation FromBfres(SkeletalAnim anim) => new()
    {
        Name = anim.Name,
        FrameCount = anim.FrameCount,
        Loop = anim.Loop,
        Quaternion = anim.FlagsRotate == SkeletalAnimFlagsRotate.Quaternion,
        Tracks = anim.BoneAnims.Select(b => new BoneTrack
        {
            BoneName = b.Name,
            BaseScale = b.FlagsBase.HasFlag(BoneAnimFlagsBase.Scale) ? new Vector3(b.BaseData.Scale.X, b.BaseData.Scale.Y, b.BaseData.Scale.Z) : null,
            BaseRotation = b.FlagsBase.HasFlag(BoneAnimFlagsBase.Rotate) ? new Vector4(b.BaseData.Rotate.X, b.BaseData.Rotate.Y, b.BaseData.Rotate.Z, b.BaseData.Rotate.W) : null,
            BaseTranslation = b.FlagsBase.HasFlag(BoneAnimFlagsBase.Translate) ? new Vector3(b.BaseData.Translate.X, b.BaseData.Translate.Y, b.BaseData.Translate.Z) : null,
            Curves = b.Curves.Select(AnimationCurve.FromBfres).ToList(),
            SegmentScaleCompensate = b.ApplySegmentScaleCompensate,
        }).ToList(),
    };

    /// <summary>Wraps (looping) or clamps a frame into the animation's range.</summary>
    public float NormalizeFrame(float frame)
    {
        if (FrameCount <= 0)
            return 0;
        if (Loop)
        {
            float f = frame % FrameCount;
            return f < 0 ? f + FrameCount : f;
        }
        return Math.Clamp(frame, 0, FrameCount);
    }
}

/// <summary>A bone visibility animation (FBVA): per bone, whether shapes bound to it are drawn.</summary>
public sealed class VisibilityAnimation
{
    public required string Name { get; init; }
    public required int FrameCount { get; init; }
    public required bool Loop { get; init; }
    public required IReadOnlyList<string> BoneNames { get; init; }
    public required bool[] BaseValues { get; init; }

    /// <summary>Curves whose <see cref="AnimationCurve.Target"/> is an index into <see cref="BoneNames"/>.</summary>
    public required IReadOnlyList<AnimationCurve> Curves { get; init; }

    public static VisibilityAnimation FromBfres(VisibilityAnim anim) => new()
    {
        Name = anim.Name,
        FrameCount = anim.FrameCount,
        Loop = anim.Loop,
        BoneNames = anim.Names?.ToList() ?? [],
        BaseValues = anim.BaseDataList ?? [],
        Curves = anim.Curves.Select(AnimationCurve.FromBfres).ToList(),
    };

    /// <summary>Wraps (looping) or clamps a frame into the animation's range.</summary>
    public float NormalizeFrame(float frame)
    {
        if (FrameCount <= 0)
            return 0;
        if (Loop)
        {
            float f = frame % FrameCount;
            return f < 0 ? f + FrameCount : f;
        }
        return Math.Clamp(frame, 0, FrameCount);
    }

    /// <summary>Visibility per bone name at a frame (bones the animation doesn't name keep what's in the output).</summary>
    public void Evaluate(float frame, IDictionary<string, bool> output)
    {
        for (int i = 0; i < BoneNames.Count; i++)
            output[BoneNames[i]] = i < BaseValues.Length && BaseValues[i];
        foreach (var curve in Curves)
            if (curve.Target >= 0 && curve.Target < BoneNames.Count)
                output[BoneNames[curve.Target]] = curve.Evaluate(frame) >= 0.5f;
    }
}

/// <summary>A posed skeleton: local and world transforms, plus the skinning palette for the GPU.</summary>
public sealed class Pose
{
    private readonly SkeletonData _skeleton;
    private readonly BoneTransform[] _local;
    private readonly bool[] _compensate;

    public Pose(SkeletonData skeleton)
    {
        _skeleton = skeleton;
        _local = new BoneTransform[skeleton.Bones.Count];
        _compensate = new bool[skeleton.Bones.Count];
        World = new Matrix4x4[skeleton.Bones.Count];
        Skinning = new Matrix4x4[skeleton.Bones.Count];
        Reset();
    }

    /// <summary>Bone world matrices in model space.</summary>
    public Matrix4x4[] World { get; }

    /// <summary>InverseBindWorld · World per bone (what the vertex shader multiplies bind-pose vertices by).</summary>
    public Matrix4x4[] Skinning { get; }

    /// <summary>Sets the bind pose.</summary>
    public void Reset()
    {
        for (int i = 0; i < _local.Length; i++)
        {
            _local[i] = _skeleton.Bones[i].Bind;
            _compensate[i] = false;
        }
        Update();
    }

    /// <summary>Poses the skeleton with an animation at a frame (bones it doesn't animate take their bind pose).</summary>
    public void Apply(SkeletalAnimation animation, float frame)
    {
        for (int i = 0; i < _local.Length; i++)
        {
            _local[i] = _skeleton.Bones[i].Bind;
            _compensate[i] = false;
        }
        frame = animation.NormalizeFrame(frame);
        foreach (var track in animation.Tracks)
        {
            int bone = _skeleton.IndexOf(track.BoneName);
            if (bone < 0)
                continue;
            _local[bone] = track.Evaluate(frame, _skeleton.Bones[bone].Bind, animation.Quaternion);
            _compensate[bone] = track.SegmentScaleCompensate;
        }
        Update();
    }

    private void Update()
    {
        var bones = _skeleton.Bones;
        for (int i = 0; i < bones.Count; i++)
        {
            var local = _local[i];
            int parent = bones[i].Parent;
            Matrix4x4 matrix;
            if (parent >= 0 && _compensate[i])
            {
                // Maya-style segment scale compensation: undo the parent's scale before translating.
                var parentScale = _local[parent].Scale;
                var inverse = new Vector3(Inv(parentScale.X), Inv(parentScale.Y), Inv(parentScale.Z));
                matrix = Matrix4x4.CreateScale(local.Scale) * Matrix4x4.CreateFromQuaternion(local.Rotation)
                       * Matrix4x4.CreateScale(inverse) * Matrix4x4.CreateTranslation(local.Translation);
            }
            else
            {
                matrix = local.ToMatrix();
            }
            World[i] = parent >= 0 ? matrix * World[parent] : matrix;
            Skinning[i] = _skeleton.InverseBindWorld[i] * World[i];
        }
    }

    private static float Inv(float v) => MathF.Abs(v) > 1e-6f ? 1 / v : 1;
}
