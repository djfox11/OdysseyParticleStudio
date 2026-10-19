using System.Numerics;
using OdysseyParticleStudio.Smo.Graphics;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// An area's lighting as the game sets it up from a graphics preset: the directional light (direction and the 2×1 colour
/// map alRenderDirLightColor draws: sky in texel 0, black in SMO, the light colour in texel 1) and, per material category,
/// the light cube composed from the preset's light map. Changing the preset or base angle rebuilds what depends on it.
/// </summary>
public sealed class GameLighting : IDisposable
{
    private readonly GraphicsLibrary _library;
    private readonly MaterialLightMaps _lightMaps;
    private readonly Dictionary<string, int> _cubes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _spheres = new(StringComparer.Ordinal);
    private int _lightTexture;

    public GameLighting(GraphicsLibrary library, MaterialLightMaps lightMaps)
    {
        _library = library;
        _lightMaps = lightMaps;
    }

    public GraphicsPreset? Preset { get; private set; }

    /// <summary>The graphics area's base angle (degrees about X, Y, Z), which rotates its lights.</summary>
    public Vector3 BaseAngle { get; private set; }

    public bool IsActive => Preset != null;

    /// <summary>
    /// The stage cube map (HDR-encoded RGBA8, agl layout) the light cubes are composed onto and fog takes the sky from;
    /// 0 for none. Changing it rebuilds the light cubes.
    /// </summary>
    public int StageCube
    {
        get => _stageCube;
        set
        {
            if (value == _stageCube)
                return;
            _stageCube = value;
            _cubes.Clear();
        }
    }
    private int _stageCube;

    /// <summary>
    /// Whether the preset's height fog (YFog) applies. It fogs everything below a world height (e.g. New Donk's night streets
    /// sit above a black fog at Y 1260), so it only makes sense with the actor at its height in the stage.
    /// </summary>
    public bool HeightFog { get; set; }

    /// <summary>The world height the previewed actor stands at, for height fog (the preview draws it at 0).</summary>
    public float Elevation { get; set; }

    public void Set(GraphicsPreset? preset, Vector3 baseAngle)
    {
        if (ReferenceEquals(preset, Preset) && baseAngle == BaseAngle)
            return;
        Preset = preset;
        BaseAngle = baseAngle;
        _cubes.Clear();
        _spheres.Clear();
        UpdateLightTexture();
    }

    /// <summary>
    /// World-space direction towards the directional light: the negated DirectionParam direction rotated by the base angle
    /// (al::DirectionalLightKeeper::calcLightDirFrom, al::GraphicsSystemInfo::tryDirectionalLightInfo).
    /// </summary>
    public Vector3? LightToward => Preset is { } p ? -Rotate(p.LightDirection, BaseAngle) : null;

    public int DirectionalLightTexture => _lightTexture;

    /// <summary>
    /// What effects see of this lighting (their scene block): exposure, the light, and the fog that's on (height fog with
    /// <see cref="HeightFog"/>, its plane moved by <see cref="Elevation"/>).
    /// </summary>
    public Sim.SceneLighting? SceneForEffects()
    {
        if (Preset is not { } p || LightToward is not { } toward)
            return null;
        static Sim.SceneFog Fog(FogParam f, float elevation) =>
            new(new Vector3(f.Color.X, f.Color.Y, f.Color.Z), f.Slope, f.Start - elevation, f.Max);
        return new Sim.SceneLighting(p.Hdr.Exposure, p.LightColor, -toward,
            p.Fog.Enabled ? Fog(p.Fog, 0) : null,
            p.YFog.Enabled && HeightFog ? Fog(p.YFog, Elevation) : null);
    }

    /// <summary>The composed light cube for a material category (0 if the preset has none for it).</summary>
    public int CubeFor(string category)
    {
        if (Preset is not { } preset)
            return 0;
        if (_cubes.TryGetValue(category, out int cube))
            return cube;
        cube = 0;
        if (preset.Category(category)?.MapName is { } mapName && _library.GetLightMap(mapName) is { } map)
            cube = _lightMaps.GetCube(map, BaseAngle, _stageCube);
        return _cubes[category] = cube;
    }

    /// <summary>The sphere light map for a material category (0 if the preset has none for it).</summary>
    public int SphereFor(string category)
    {
        if (Preset is not { } preset)
            return 0;
        if (_spheres.TryGetValue(category, out int sphere))
            return sphere;
        sphere = 0;
        if (preset.Category(category)?.SphereMapName is { } name && _library.GetLightMap(name) is { } map)
            sphere = _lightMaps.GetSphere(map);
        return _spheres[category] = sphere;
    }

    /// <summary>Why a light cube couldn't be built, or null.</summary>
    public string? Error => _lightMaps.Error;

    internal static Vector3 Rotate(Vector3 v, Vector3 degrees)
    {
        const float toRadians = MathF.PI / 180;
        v = Vector3.Transform(v, Matrix4x4.CreateRotationX(degrees.X * toRadians));
        v = Vector3.Transform(v, Matrix4x4.CreateRotationY(degrees.Y * toRadians));
        return Vector3.Transform(v, Matrix4x4.CreateRotationZ(degrees.Z * toRadians));
    }

    private void UpdateLightTexture()
    {
        if (_lightTexture == 0)
        {
            _lightTexture = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, _lightTexture);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        }
        var color = Preset?.LightColor ?? Vector4.Zero;
        float[] texels = [0, 0, 0, 1, color.X, color.Y, color.Z, 1];
        GL.BindTexture(TextureTarget.Texture2D, _lightTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba16f, 2, 1, 0, PixelFormat.Rgba, PixelType.Float, texels);
        GL.BindTexture(TextureTarget.Texture2D, 0);
    }

    public void Dispose()
    {
        if (_lightTexture != 0)
            GL.DeleteTexture(_lightTexture);
    }
}
