using System.Collections.Concurrent;
using System.Numerics;
using OdysseyParticleStudio.Formats;

namespace OdysseyParticleStudio.Smo.Graphics;

/// <summary>One light of a light map (LightMapList entries 1–32), as the game reads it.</summary>
/// <param name="Angle">Longitude (X) and latitude (Y) in degrees.</param>
/// <param name="Scale">LightScale in degrees: how far the highlight is pulled across the lobe.</param>
public sealed record LightMapLight(Vector2 Angle, Vector4 Color, float Intensity, float Scale, float DampPow);

/// <summary>
/// A light map (SystemData/LightMapList.szs): a set of directional lights that alLightMap turns into a prefiltered cube
/// (or, for sphere maps, a view-space sphere) that materials sample for their ambient and specular light.
/// </summary>
public sealed class LightMapParam
{
    public required string Name { get; init; }

    /// <summary>Added to every light's longitude/latitude, in degrees.</summary>
    public Vector2 BaseAngle { get; init; }
    public bool IsSphere { get; init; }
    public bool IsRing { get; init; }
    public Vector4 RimColor { get; init; }
    public float RimPow { get; init; }
    public float RimWidth { get; init; }

    /// <summary>The enabled lights, in file order (the order the game packs them).</summary>
    public required IReadOnlyList<LightMapLight> Lights { get; init; }

    public static LightMapParam Parse(string name, IReadOnlyDictionary<string, object?> root)
    {
        var entries = root.GetList("LightArray").Hashes().ToList();
        var head = entries.FirstOrDefault() ?? new Dictionary<string, object?>();
        var lights = entries.Skip(1)
            .Where(e => e.GetBool("IsEnable") == true)
            .Select(e => new LightMapLight(GraphicsValues.Vector2(e, "LightAngle"), GraphicsValues.Color(e, "LightColor"),
                e.GetFloat("LightIntencity") ?? 1, e.GetFloat("LightScale") ?? 0, e.GetFloat("LightDampPow") ?? 1))
            .ToList();
        return new LightMapParam
        {
            Name = head.GetString("Name") ?? name,
            BaseAngle = GraphicsValues.Vector2(head, "BaseAngle"),
            IsSphere = head.GetBool("IsEnableSphere") ?? false,
            IsRing = head.GetBool("IsEnableRing") ?? false,
            RimColor = GraphicsValues.Color(head, "RimColor"),
            RimPow = head.GetFloat("RimPow") ?? 1,
            RimWidth = head.GetFloat("RimWidth") ?? 0,
            Lights = lights,
        };
    }
}

/// <summary>A preset's light maps for one material category (MaterialLight.MaterialLightCategory).</summary>
public sealed record MaterialLightCategory(string Category, string? MapName, string? SphereMapName, bool ForceRoughness, float Roughness);

/// <summary>Distance fog (Fog) or height fog (YFog) of a preset.</summary>
/// <param name="Deferred">Applied in the deferred lighting pass (IsDeferredFog) rather than by the separate fog pass.</param>
public sealed record FogParam(bool Enabled, bool Deferred, Vector4 Color, float Start, float Slope, float Max, bool ApplySky, float SkyMip,
    float NoiseIntensity, float NoiseDistCoef, float NoiseTexCrdScale, Vector3 NoiseTexCrdVelocity, int DistanceSlope, float DistanceSlopeScale,
    int BlendType = 0, bool InWater = false);

/// <summary>The HdrCompose section: exposure and the tonemap curve.</summary>
public sealed record HdrComposeParam(float Exposure, int ToneMapType, Vector3 ToneMapPowerBase,
    float Toe, float Shoulder, float BlackPoint, float WhitePoint, float CrossOver,
    float ShoulderStrength, float LinearStrength, float LinearAngle, float ToeStrength, float ToeNumerator, float ToeDenominator,
    float ToonShadeRate, Vector3 ToonStep, Vector3 ToonWidth)
{
    /// <summary>
    /// The S-curve's rational toe and shoulder, (a, c, b, d) for (a·x + b)/(c·x + d) on either side of the crossover, as
    /// al::HdrCompose::draw computes them (Mike Day's tone operator): black point b, white point w, crossover c, toe
    /// strength t, shoulder strength s.
    /// </summary>
    public (Vector4 Toe, Vector4 Shoulder) SCurveCoefficients()
    {
        float b = BlackPoint, w = WhitePoint, c = CrossOver, t = Toe, s = Shoulder;
        float toeSpan = (c - b) * (1 - t);
        float k = toeSpan / MathF.Max(toeSpan + (w - c) * (1 - s), 0.0001f);
        var toe = new Vector4(k * (1 - t), -t, -(1 - t) * b * k, c - b * (1 - t));
        float shoulderDenominator = w * (1 - s) - c;
        var shoulder = new Vector4(1 - k + s * k, s, shoulderDenominator * k - c * (1 - k), shoulderDenominator);
        return (toe, shoulder);
    }

    /// <summary>The S-curve (tone map type 8) as the shader evaluates it per channel.</summary>
    public float SCurve(float x)
    {
        var (toe, shoulder) = SCurveCoefficients();
        var k = x < CrossOver ? toe : shoulder;
        return (k.X * x + k.Z) / (k.Y * x + k.W);
    }
}

/// <summary>An area graphics preset (SystemData/GraphicsPreset.szs): lights, fog, tonemap and light maps per material category.</summary>
public sealed class GraphicsPreset
{
    public required string Name { get; init; }

    /// <summary>The preset's file name in GraphicsPreset.szs (what areas refer to; its companion files share it).</summary>
    public required string FileName { get; init; }

    /// <summary>The directional light's colour (HDR; alpha unused).</summary>
    public Vector4 LightColor { get; init; }

    /// <summary>DirectionParam: longitude (X) and latitude (Y) in radians.</summary>
    public Vector2 LightAngle { get; init; }
    public required FogParam Fog { get; init; }
    public required FogParam YFog { get; init; }
    public required HdrComposeParam Hdr { get; init; }
    public required IReadOnlyList<MaterialLightCategory> Categories { get; init; }
    public string? SkyName { get; init; }

    /// <summary>The whole file, for the inspector.</summary>
    public required IReadOnlyDictionary<string, object?> Raw { get; init; }

    /// <summary>The direction the directional light travels, in world space.</summary>
    public Vector3 LightDirection => GraphicsValues.DirectionFromLongitudeLatitude(LightAngle.X, LightAngle.Y);

    /// <summary>The category's light maps; categories the preset doesn't list (or leaves unnamed) use "Default".</summary>
    public MaterialLightCategory? Category(string category) =>
        Categories.FirstOrDefault(c => c.Category == category && (c.MapName != null || c.SphereMapName != null))
        ?? Categories.FirstOrDefault(c => c.Category == GraphicsValues.DefaultCategory);

    public static GraphicsPreset Parse(string name, IReadOnlyDictionary<string, object?> root)
    {
        var empty = new Dictionary<string, object?>();
        var light = root.GetHash("DirectionalLight") ?? empty;
        var hdr = root.GetHash("HdrCompose") ?? empty;
        var categories = (root.GetHash("MaterialLight") ?? empty).GetList("MaterialLightCategory").Hashes()
            .Where(c => !string.IsNullOrEmpty(c.GetString("CategoryName")))
            .Select(c => new MaterialLightCategory(c.GetString("CategoryName")!, NullIfEmpty(c.GetString("MapName")),
                NullIfEmpty(c.GetString("SphereMapName")), c.GetBool("IsForceRoughness") ?? false, c.GetFloat("Roughness") ?? 1))
            .ToList();
        return new GraphicsPreset
        {
            Name = (root.GetHash("Name") ?? empty).GetString("Name") ?? name,
            FileName = name,
            LightColor = GraphicsValues.Color(light, "Color"),
            LightAngle = GraphicsValues.Vector2(light, "DirectionParam"),
            Fog = ParseFog(root.GetHash("Fog") ?? empty),
            YFog = ParseFog(root.GetHash("YFog") ?? empty),
            Hdr = new HdrComposeParam(hdr.GetFloat("Exposure") ?? 1, hdr.GetInt("ToneMapType") ?? 0, GraphicsValues.Vector3(hdr, "ToneMapPowerBase"),
                hdr.GetFloat("Toe") ?? 0, hdr.GetFloat("Sholuder") ?? 0, hdr.GetFloat("BlackPoint") ?? 0, hdr.GetFloat("WhitePoint") ?? 1,
                hdr.GetFloat("CrossOver") ?? 0.5f, hdr.GetFloat("ShoulderStrength") ?? 0, hdr.GetFloat("LinearStrength") ?? 0,
                hdr.GetFloat("LinearAngle") ?? 0, hdr.GetFloat("ToeStrength") ?? 0, hdr.GetFloat("ToeNumerator") ?? 0,
                hdr.GetFloat("ToeDenominator") ?? 1, hdr.GetFloat("ToonShadeRate") ?? 0, GraphicsValues.Vector3(hdr, "ToonStep"),
                GraphicsValues.Vector3(hdr, "ToonWidth")),
            Categories = categories,
            SkyName = NullIfEmpty((root.GetHash("Sky") ?? empty).GetString("Name")),
            Raw = root,
        };
    }

    private static FogParam ParseFog(IReadOnlyDictionary<string, object?> fog) => new(
        fog.GetBool("IsEnable") ?? false, fog.GetBool("IsDeferredFog") ?? false, GraphicsValues.Color(fog, "Color"), fog.GetFloat("Start") ?? 0, fog.GetFloat("Slope") ?? 0,
        fog.GetFloat("Max") ?? 1, fog.GetBool("IsApplySky") ?? false, fog.GetFloat("SkyMip") ?? 0, fog.GetFloat("NoiseIntensity") ?? 0,
        fog.GetFloat("NoiseDistCoef") ?? 0, fog.GetFloat("NoiseTexCrdScale") ?? 0, GraphicsValues.Vector3(fog, "NoiseTexCrdVelocity"),
        fog.GetInt("DistanceSlope") ?? 0, fog.GetFloat("DistanceSlopeScale") ?? 0, fog.GetInt("BlendType") ?? 0, fog.GetBool("IsInWater") ?? false);

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}

/// <summary>A stage area's graphics (StageData/&lt;Stage&gt;Design.szs GraphicsArea.byml).</summary>
/// <param name="Suffix">The scenario suffix ("" for the default, "Scenario2"…).</param>
/// <param name="BaseAngle">Rotates the area's light maps: X, Y, Z in degrees.</param>
public sealed record GraphicsArea(string AreaName, string PresetName, string Suffix, string? CubeMapUnit, Vector3 BaseAngle);

/// <summary>
/// The game's graphics settings from the user's romfs: area presets, light maps and each stage's graphics areas. Files are
/// parsed on first use.
/// </summary>
public sealed class GraphicsLibrary
{
    private readonly GameRomFs _romFs;
    private readonly SarcArchive _presets;
    private readonly SarcArchive _lightMaps;
    private readonly ConcurrentDictionary<string, GraphicsPreset?> _presetCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, LightMapParam?> _lightMapCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ColorCorrection?> _colorCorrectionCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<GraphicsArea>> _areaCache = new(StringComparer.Ordinal);

    private GraphicsLibrary(GameRomFs romFs, SarcArchive presets, SarcArchive lightMaps)
    {
        _romFs = romFs;
        _presets = presets;
        _lightMaps = lightMaps;
        PresetNames = Names(presets).Where(n => n != "GraphicsPresetList").ToList(); // the list is an index, not a preset
        LightMapNames = Names(lightMaps);
        StageNames = Directory.Exists(StageDirectory)
            ? Directory.EnumerateFiles(StageDirectory, "*Design.szs").Select(p => Path.GetFileName(p)[..^"Design.szs".Length])
                .Order(StringComparer.Ordinal).ToList()
            : [];
    }

    public static GraphicsLibrary Load(GameRomFs romFs)
    {
        string system = Path.Combine(romFs.Root, "SystemData");
        return new GraphicsLibrary(romFs, SarcArchive.Open(Path.Combine(system, "GraphicsPreset.szs")),
            SarcArchive.Open(Path.Combine(system, "LightMapList.szs")));
    }

    private string StageDirectory => Path.Combine(_romFs.Root, "StageData");

    public IReadOnlyList<string> PresetNames { get; }
    public IReadOnlyList<string> LightMapNames { get; }

    /// <summary>Stages with a design archive (graphics areas), sorted.</summary>
    public IReadOnlyList<string> StageNames { get; }

    public GraphicsPreset? GetPreset(string name) => _presetCache.GetOrAdd(name, n =>
        Hash(_presets, n) is { } root ? GraphicsPreset.Parse(n, root) : null);

    /// <summary>A preset's colour correction (&lt;name&gt;.baglcc), or null if it has none or it can't be read.</summary>
    public ColorCorrection? GetColorCorrection(string presetName) => _colorCorrectionCache.GetOrAdd(presetName, n =>
    {
        if (_presets.Find(n + ".baglcc") is not { } entry)
            return null;
        try { return ColorCorrection.Parse(entry.Data); }
        catch (InvalidDataException) { return null; }
    });

    public LightMapParam? GetLightMap(string name) => _lightMapCache.GetOrAdd(name, n =>
        Hash(_lightMaps, n) is { } root ? LightMapParam.Parse(n, root) : null);

    /// <summary>A stage's graphics areas in file order (empty if the stage has none).</summary>
    public IReadOnlyList<GraphicsArea> GetStageAreas(string stage) => _areaCache.GetOrAdd(stage, s =>
    {
        string path = Path.Combine(StageDirectory, s + "Design.szs");
        if (!File.Exists(path) || Hash(SarcArchive.Open(path), "GraphicsArea") is not { } root)
            return [];
        return root.GetList("GraphicsAreaParamArray").Hashes()
            .Select(a => new GraphicsArea(a.GetString("AreaName") ?? "", a.GetString("PresetName") ?? "", a.GetString("SuffixName") ?? "",
                a.GetString("CubeMapUnitName"), GraphicsValues.Vector3(a, "BaseAngle")))
            .Where(a => a.PresetName.Length > 0)
            .ToList();
    });

    private static IReadOnlyList<string> Names(SarcArchive archive) => archive.Entries
        .Where(e => e.Name.EndsWith(".byml", StringComparison.Ordinal))
        .Select(e => e.Name[..^".byml".Length]).Order(StringComparer.Ordinal).ToList();

    private static IReadOnlyDictionary<string, object?>? Hash(SarcArchive archive, string name) =>
        archive.Find(name + ".byml") is { } entry ? BymlReader.Parse(entry.Data.ToArray()) as IReadOnlyDictionary<string, object?> : null;
}

public static class GraphicsValues
{
    /// <summary>The material category of models whose actor names none (and of preset categories left unnamed).</summary>
    public const string DefaultCategory = "Default";

    /// <summary>
    /// al::calcDirFromLongitudeLatitude: the direction a light travels, from its longitude and latitude in radians. Latitude
    /// +90° points straight down (light from above); longitude 0 points along −Z at the horizon.
    /// </summary>
    public static Vector3 DirectionFromLongitudeLatitude(float longitude, float latitude)
    {
        float rho = -MathF.Cos(latitude);
        return new Vector3(MathF.Sin(longitude) * rho, -MathF.Sin(latitude), MathF.Cos(longitude) * rho);
    }

    internal static Vector2 Vector2(IReadOnlyDictionary<string, object?> hash, string key) =>
        hash.GetHash(key) is { } v ? new Vector2(v.GetFloat("X") ?? 0, v.GetFloat("Y") ?? 0) : default;

    internal static Vector3 Vector3(IReadOnlyDictionary<string, object?> hash, string key) =>
        hash.GetHash(key) is { } v ? new Vector3(v.GetFloat("X") ?? 0, v.GetFloat("Y") ?? 0, v.GetFloat("Z") ?? 0) : default;

    internal static Vector4 Color(IReadOnlyDictionary<string, object?> hash, string key) =>
        hash.GetHash(key) is { } v ? new Vector4(v.GetFloat("R") ?? 0, v.GetFloat("G") ?? 0, v.GetFloat("B") ?? 0, v.GetFloat("A") ?? 1) : default;
}
