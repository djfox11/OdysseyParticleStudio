using System.Numerics;
using ImGuiNET;
using OdysseyParticleStudio.Rendering;

namespace OdysseyParticleStudio.UI;

/// <summary>Orbit camera for a viewport: left-drag orbits, right/middle-drag pans, wheel zooms, framed on a sphere.</summary>
public sealed class OrbitView
{
    public float Yaw = 0.6f, Pitch = 0.35f, Zoom = 1f;
    public Vector3 Pan;

    public void Reset()
    {
        Yaw = 0.6f;
        Pitch = 0.35f;
        Zoom = 1;
        Pan = Vector3.Zero;
    }

    /// <summary>Applies mouse input over the last item (the viewport's invisible button) and returns the camera.</summary>
    public ParticleCamera Update(Vector2 size, Vector3 center, float radius, bool hovered, bool active)
    {
        var io = ImGui.GetIO();
        if (active && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            Yaw -= io.MouseDelta.X * 0.008f;
            Pitch = Math.Clamp(Pitch + io.MouseDelta.Y * 0.008f, -1.45f, 1.45f);
        }
        if (hovered && io.MouseWheel != 0)
            Zoom = Math.Clamp(Zoom * MathF.Pow(0.88f, io.MouseWheel), 0.05f, 20f);
        var camera = Build(size, center, radius, out float distance);
        if (hovered && (ImGui.IsMouseDragging(ImGuiMouseButton.Right) || ImGui.IsMouseDragging(ImGuiMouseButton.Middle)))
        {
            Pan += (-camera.Right * io.MouseDelta.X + camera.Up * io.MouseDelta.Y) * (distance / size.Y * 1.1f);
            camera = Build(size, center, radius, out _);
        }
        return camera;
    }

    public ParticleCamera Build(Vector2 size, Vector3 center, float radius, out float distance)
    {
        distance = radius * 2.6f * Zoom;
        var eyeDir = new Vector3(MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch), MathF.Cos(Pitch) * MathF.Cos(Yaw));
        var target = center + Pan;
        var eye = target + eyeDir * distance;
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);
        float near = MathF.Max(distance * 0.01f, 0.1f), far = distance * 20;
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4, size.X / size.Y, near, far);
        var forward = -eyeDir;
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        return new ParticleCamera(view, proj, eye, right, up, forward, near, far);
    }

    /// <summary>Projects a world point to screen coordinates inside the viewport rectangle.</summary>
    public static bool Project(ParticleCamera camera, Vector2 min, Vector2 size, Vector3 p, out Vector2 screen)
    {
        var clip = Vector4.Transform(new Vector4(p, 1), camera.ViewProjection);
        screen = default;
        if (clip.W <= 1e-3f)
            return false;
        screen = min + new Vector2((clip.X / clip.W + 1) * 0.5f * size.X, (1 - clip.Y / clip.W) * 0.5f * size.Y);
        return true;
    }
}
