using System.Buffers.Binary;
using System.Numerics;

namespace OdysseyParticleStudio.Sim;

/// <summary>
/// EP04 area loop: particles wrap around inside a box, so snow, dust or sparks fill the space around the camera.
/// The game's vertex shaders do the wrapping from sysEmitterPluginUniformBlock (<see cref="GameUniforms.AreaLoopPlugin"/>).
/// The preview centres the box on the emitter rather than the camera.
/// <para>Layout (inferred from SMO's 23 uses): edge-fade distances (0x0), box size (0x10), centre offset (0x20).</para>
/// </summary>
public sealed record AreaLoop(Vector3 FadeDistance, Vector3 Size, Vector3 Offset)
{
    public static AreaLoop? Parse(byte[]? data)
    {
        if (data is not { Length: >= 0x2C })
            return null;
        Vector3 Vec3(int o) => new(
            BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(o)),
            BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(o + 4)),
            BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(o + 8)));
        var size = Vec3(0x10);
        return size.X > 0 && size.Y > 0 && size.Z > 0 ? new AreaLoop(Vec3(0x0), size, Vec3(0x20)) : null;
    }

    public Vector3 HalfSize => Size * 0.5f;

    public Vector3 Center(in Matrix4x4 emitter) => emitter.Translation + Offset;

    /// <summary>A world position wrapped into the box, and its edge-fade alpha (as the shaders compute both).</summary>
    public (Vector3 Position, float Alpha) Wrap(Vector3 world, Vector3 center)
    {
        var half = HalfSize;
        var u = (world - center) / Size + new Vector3(0.5f);
        u -= new Vector3(MathF.Floor(u.X), MathF.Floor(u.Y), MathF.Floor(u.Z));
        var wrapped = center + (u - new Vector3(0.5f)) * 2 * half;

        float alpha = 1;
        for (int axis = 0; axis < 3; axis++)
        {
            if (FadeDistance[axis] <= 0)
                continue;
            float fromEdge = 1 - MathF.Abs(u[axis] * 2 - 1); // 1 at the centre, 0 at the faces
            alpha *= Math.Clamp(fromEdge * half[axis] / FadeDistance[axis], 0, 1);
        }
        return (wrapped, alpha);
    }
}
