namespace OdysseyParticleStudio.Smo;

/// <summary>Locates SMO effect files inside a user-provided romfs dump. Game data is never copied or redistributed.</summary>
public sealed class GameRomFs
{
    public string Root { get; }

    public string EffectPtclPath => Path.Combine(Root, "EffectData", "EffectPtcl.szs");
    public string EffectPtclPatchPath => Path.Combine(Root, "EffectData", "EffectPtclPatch.szs");
    public string EffectDataBasePath => Path.Combine(Root, "EffectData", "EffectDataBase.szs");
    public string ObjectDataDirectory => Path.Combine(Root, "ObjectData");

    private GameRomFs(string root) => Root = root;

    /// <summary>
    /// Accepts the romfs folder itself or a dump folder that contains "romfs". Returns null with a reason when invalid.
    /// </summary>
    public static GameRomFs? TryOpen(string? path, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "No romfs path set.";
            return null;
        }

        path = path.Trim().Trim('"');
        foreach (var candidate in new[] { path, Path.Combine(path, "romfs") })
        {
            if (File.Exists(Path.Combine(candidate, "EffectData", "EffectPtcl.szs")))
                return new GameRomFs(Path.GetFullPath(candidate));
        }

        error = Directory.Exists(path)
            ? $"\"{path}\" does not contain EffectData/EffectPtcl.szs. Point this at the SMO romfs folder."
            : $"\"{path}\" does not exist.";
        return null;
    }
}
