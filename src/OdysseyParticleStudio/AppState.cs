using OdysseyParticleStudio.Rendering;
using OdysseyParticleStudio.Smo;

namespace OdysseyParticleStudio;

public enum LoadStatus
{
    NotLoaded,
    Loading,
    Loaded,
    Failed,
}

/// <summary>
/// Shared application state: the loaded catalog, the current selection with back/forward history,
/// and requests for the browser to reveal an item selected elsewhere.
/// </summary>
public sealed class AppState
{
    private readonly List<object> _history = [];
    private int _historyIndex = -1;

    public AppState(AppConfig config) => Config = config;

    public AppConfig Config { get; }
    public EffectCatalog? Catalog { get; private set; }
    public LoadStatus Status { get; private set; }
    public string StatusMessage { get; private set; } = "";
    public string? LoadError { get; private set; }

    /// <summary>EmitterSetNode, EmitterNode, TextureEntry, PrimitiveEntry, ActorEffectTable or ActorEffect.</summary>
    public object? Selected { get; private set; }

    /// <summary>Incremented on every selection change, so panels can reset per-selection state.</summary>
    public int SelectionVersion { get; private set; }

    /// <summary>Set when something outside the browser selected an item that the browser should scroll to.</summary>
    public object? RevealRequest { get; set; }

    public bool CanGoBack => _historyIndex > 0;
    public bool CanGoForward => _historyIndex < _history.Count - 1;

    public void Select(object? item, bool reveal = false)
    {
        if (Equals(item, Selected))
            return;
        SetSelected(item);
        if (item != null)
        {
            if (_historyIndex < _history.Count - 1)
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            _history.Add(item);
            if (_history.Count > 200)
                _history.RemoveAt(0);
            _historyIndex = _history.Count - 1;
        }
        if (reveal)
            RevealRequest = item;
    }

    public void GoBack()
    {
        if (!CanGoBack) return;
        _historyIndex--;
        SetSelected(_history[_historyIndex]);
        RevealRequest = Selected;
    }

    public void GoForward()
    {
        if (!CanGoForward) return;
        _historyIndex++;
        SetSelected(_history[_historyIndex]);
        RevealRequest = Selected;
    }

    private void SetSelected(object? item)
    {
        Selected = item;
        SelectionVersion++;
    }

    /// <summary>Loads the romfs in the background. Results are applied on the render thread.</summary>
    public void BeginLoad(string? romFsPath)
    {
        if (Status == LoadStatus.Loading)
            return;

        var romFs = GameRomFs.TryOpen(romFsPath, out string error);
        if (romFs == null)
        {
            Status = LoadStatus.Failed;
            LoadError = error;
            return;
        }

        Status = LoadStatus.Loading;
        LoadError = null;
        StatusMessage = "Opening romfs…";
        var progress = new Progress<string>(m => MainThread.Post(() => StatusMessage = m));

        Task.Run(() =>
        {
            try
            {
                var catalog = EffectCatalog.Load(romFs, progress);
                MainThread.Post(() =>
                {
                    Catalog = catalog;
                    Status = LoadStatus.Loaded;
                    StatusMessage = $"Loaded {romFs.Root} in {catalog.LoadTime.TotalSeconds:F1}s";
                    Config.RomFsPath = romFs.Root;
                    Config.Save();
                    _history.Clear();
                    _historyIndex = -1;
                    SetSelected(null);
                    Loaded?.Invoke(catalog);
                });
            }
            catch (Exception ex)
            {
                MainThread.Post(() =>
                {
                    Status = LoadStatus.Failed;
                    LoadError = $"Failed to load effects: {ex.Message}";
                });
            }
        });
    }

    /// <summary>Returns to the setup screen so a different romfs can be chosen.</summary>
    public void UnloadForSetup()
    {
        if (Status == LoadStatus.Loading)
            return;
        Catalog = null;
        Status = LoadStatus.NotLoaded;
        LoadError = null;
        _history.Clear();
        _historyIndex = -1;
        SetSelected(null);
    }

    public event Action<EffectCatalog>? Loaded;
}
