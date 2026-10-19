using System.Numerics;
using ImGuiNET;
using OdysseyParticleStudio.Rendering;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.UI;

/// <summary>Orbitable 3D preview of a primitive mesh.</summary>
public sealed class PrimitiveViewer(UiContext ctx)
{
    private OrbitCamera _camera = new();
    private bool _wireframe = true;
    private bool _uvChecker;
    private PrimitiveEntry? _current;

    public void Draw(PrimitiveEntry primitive)
    {
        if (!ReferenceEquals(primitive, _current))
        {
            _current = primitive;
            _camera = new OrbitCamera();
        }

        ImGui.Checkbox("Wireframe", ref _wireframe);
        ImGui.SameLine(0, Widgets.S(12));
        ImGui.Checkbox("UV checker", ref _uvChecker);
        ImGui.SameLine(0, Widgets.S(12));
        if (ImGui.Button("Reset view"))
            _camera = new OrbitCamera();

        PrimitiveMesh mesh;
        try
        {
            mesh = primitive.GetMesh();
        }
        catch (Exception ex)
        {
            Widgets.TextColored(Theme.Error, $"Could not read this primitive: {ex.Message}");
            return;
        }
        ImGui.SameLine(0, Widgets.S(16));
        Widgets.TextDim($"{mesh.Positions.Length:N0} vertices · {mesh.TriangleCount:N0} triangles · drag to orbit, wheel to zoom");

        var region = Vector2.Max(ImGui.GetContentRegionAvail(), new Vector2(16));
        ctx.PrimitivePreview.Render(primitive, (int)region.X, (int)region.Y, _camera, _wireframe, _uvChecker);
        var p = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##primview", region);
        // GL framebuffers are bottom-up; flip V for ImGui.
        ImGui.GetWindowDrawList().AddImageRounded((IntPtr)ctx.PrimitivePreview.ColorTexture, p, p + region,
            new Vector2(0, 1), new Vector2(1, 0), 0xFFFFFFFF, Widgets.S(6));

        var io = ImGui.GetIO();
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            _camera.Orbit(io.MouseDelta);
        if (ImGui.IsItemHovered() && io.MouseWheel != 0)
            _camera.Zoom(io.MouseWheel);
    }
}
