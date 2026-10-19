using System.Numerics;
using ImGuiNET;
using OdysseyParticleStudio.Rendering;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.UI;

/// <summary>Left panel: searchable lists of emitter sets, actors, textures and primitives.</summary>
public sealed class BrowserPanel
{
    public enum Tab { Sets, Actors, Textures, Primitives }

    private enum SetFilter { All, Base, Patch, UsedByActors, Unused }

    private static readonly string[] SetFilterLabels = ["All sets", "Base file", "Patch file", "Used by actors", "Not referenced"];

    private readonly UiContext _ctx;
    private readonly HashSet<object> _expanded = new(ReferenceEqualityComparer.Instance);
    private Tab _tab = Tab.Sets;
    private Tab? _forceTab;
    private string _search = "";
    private SetFilter _setFilter = SetFilter.All;
    private List<TreeRow>? _rows;
    private (Tab, string, SetFilter, int) _rowsKey;
    private int _scrollToRow = -1;
    private List<EmitterSetNode> _allSets = [];

    public BrowserPanel(UiContext ctx)
    {
        _ctx = ctx;
        ctx.State.Loaded += OnLoaded;
    }

    public string Search { get => _search; set { _search = value; _rows = null; } }

    public void SetTab(Tab tab) => _forceTab = tab;

    private void OnLoaded(EffectCatalog catalog)
    {
        _expanded.Clear();
        _rows = null;
        // One merged, name-sorted list; when a set exists in both files the patch copy sorts first.
        _allSets = catalog.Resources.SelectMany(r => r.EmitterSets)
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Resource.Source == PtclSource.Patch ? 0 : 1)
            .ToList();
    }

    public void Draw()
    {
        var catalog = _ctx.Catalog;
        HandleReveal(catalog);

        Widgets.PanelHeader(Icons.Library, "Browser");

        string[] labels =
        [
            $"Sets##sets",
            $"Actors##actors",
            $"Textures##textures",
            $"Primitives##prims",
        ];
        var newTab = (Tab)ImGuiExt.Tabs("browser_tabs", labels, (int)_tab, _forceTab is { } f ? (int)f : null);
        _forceTab = null;
        if (newTab != _tab)
        {
            _tab = newTab;
            _rows = null;
        }

        string hint = _tab switch
        {
            Tab.Sets => "Filter sets & emitters",
            Tab.Actors => "Filter actors, effects, resources",
            Tab.Textures => "Filter textures",
            _ => "Filter primitives",
        };
        float filterWidth = _tab == Tab.Sets ? ImGui.GetContentRegionAvail().X - Widgets.S(132) : -1;
        if (Widgets.SearchBox("##browser_search", ref _search, hint, filterWidth))
            _rows = null;
        if (_tab == Tab.Sets)
        {
            ImGui.SameLine(0, Widgets.S(6));
            ImGui.SetNextItemWidth(-1);
            int filter = (int)_setFilter;
            if (ImGui.Combo("##set_filter", ref filter, SetFilterLabels, SetFilterLabels.Length))
            {
                _setFilter = (SetFilter)filter;
                _rows = null;
            }
        }
        ImGui.Dummy(new Vector2(0, Widgets.S(2)));

        switch (_tab)
        {
            case Tab.Sets:
            case Tab.Actors:
                DrawTree(catalog);
                break;
            case Tab.Textures:
                DrawTextureGrid(catalog);
                break;
            case Tab.Primitives:
                DrawPrimitiveList(catalog);
                break;
        }
    }

    private void DrawTree(EffectCatalog catalog)
    {
        var key = (_tab, _search, _setFilter, _expanded.Count);
        if (_rows == null || _rowsKey != key)
        {
            _rows = _tab == Tab.Sets ? BuildSetRows(catalog) : BuildActorRows(catalog);
            _rowsKey = key;
        }

        int setCount = _rows.Count(r => r.Depth == 0);
        Widgets.TextDim(_tab == Tab.Sets ? $"{setCount} sets" : $"{setCount} actors");

        if (_pendingScrollItem != null)
        {
            _scrollToRow = _rows.FindIndex(r => r.Item.Equals(_pendingScrollItem));
            _pendingScrollItem = null;
        }

        var result = TreeList.Draw("tree", _rows, _ctx.State.Selected, _search, ref _scrollToRow);
        if (result.Toggled != null)
        {
            if (!_expanded.Remove(result.Toggled))
                _expanded.Add(result.Toggled);
            _rows = null;
        }
        if (result.Clicked != null)
            _ctx.State.Select(result.Clicked);
    }

    private object? _pendingScrollItem;

    private bool Matches(string text) => _search.Length == 0 || text.Contains(_search, StringComparison.OrdinalIgnoreCase);

    private List<TreeRow> BuildSetRows(EffectCatalog catalog)
    {
        var rows = new List<TreeRow>();
        var overridden = catalog.SetsInBothFiles.ToHashSet(StringComparer.Ordinal);

        foreach (var set in _allSets)
        {
            bool used = catalog.GetUsages(set.Name).Count > 0;
            bool keep = _setFilter switch
            {
                SetFilter.Base => set.Resource.Source == PtclSource.Base,
                SetFilter.Patch => set.Resource.Source == PtclSource.Patch,
                SetFilter.UsedByActors => used,
                SetFilter.Unused => !used,
                _ => true,
            };
            if (!keep)
                continue;

            bool setMatches = Matches(set.Name);
            bool emitterMatches = !setMatches && set.AllEmitters.Any(e => Matches(e.Name));
            if (!setMatches && !emitterMatches)
                continue;

            bool isPatch = set.Resource.Source == PtclSource.Patch;
            bool shadowed = !isPatch && overridden.Contains(set.Name);
            bool expanded = _expanded.Contains(set) || emitterMatches;
            rows.Add(new TreeRow
            {
                Item = set,
                Text = set.Name,
                HasChildren = set.Emitters.Count > 0,
                Expanded = expanded,
                Icon = Icons.Layers,
                IconColor = shadowed ? Theme.TextFaint : Theme.Accent,
                TextColor = shadowed ? Theme.TextFaint : null,
                Right = set.AllEmitters.Count.ToString(),
                Chip = isPatch ? ("PATCH", Theme.Gold) : shadowed ? ("OVERRIDDEN", Theme.TextFaint) : null,
                Tooltip = shadowed ? "The patch file defines a set with the same name (likely takes precedence)." : null,
            });
            if (expanded)
                foreach (var emitter in set.Emitters)
                    AddEmitterRows(rows, emitter, 1);
        }
        return rows;
    }

    private void AddEmitterRows(List<TreeRow> rows, EmitterNode emitter, int depth)
    {
        bool expanded = _expanded.Contains(emitter) || (_search.Length > 0 && emitter.Children.Any(c => Matches(c.Name)));
        rows.Add(new TreeRow
        {
            Item = emitter,
            Text = emitter.Name,
            Depth = depth,
            HasChildren = emitter.Children.Count > 0,
            Expanded = expanded,
            Icon = Icons.Color,
            IconColor = emitter.IsChild ? Theme.Violet : Theme.Teal,
            Right = emitter.Children.Count > 0 ? $"+{emitter.Children.Count}" : null,
        });
        if (expanded)
            foreach (var child in emitter.Children)
                AddEmitterRows(rows, child, depth + 1);
    }

    private List<TreeRow> BuildActorRows(EffectCatalog catalog)
    {
        var rows = new List<TreeRow>();
        foreach (var actor in catalog.Database.Actors)
        {
            bool actorMatches = Matches(actor.ActorName);
            var matchingEffects = actorMatches
                ? actor.Effects
                : actor.Effects.Where(e => Matches(e.Name) || e.Resources.Any(r => Matches(r.ResourceName))).ToList();
            if (!actorMatches && matchingEffects.Count == 0)
                continue;

            bool expanded = _expanded.Contains(actor) || (!actorMatches && _search.Length > 0);
            int missing = actor.Effects.Count(e => e.Resources.Any(r => catalog.FindEmitterSets(r.ResourceName).Count == 0));
            rows.Add(new TreeRow
            {
                Item = actor,
                Text = actor.ActorName,
                HasChildren = actor.Effects.Count > 0,
                Expanded = expanded,
                Icon = Icons.Contact,
                IconColor = Theme.Green,
                Right = actor.Effects.Count.ToString(),
                Chip = missing > 0 ? ($"{missing} missing", Theme.Error) : null,
            });
            if (!expanded)
                continue;
            foreach (var effect in matchingEffects)
            {
                bool resolved = effect.Resources.All(r => catalog.FindEmitterSets(r.ResourceName).Count > 0);
                string resources = string.Join(", ", effect.Resources.Select(r => r.ResourceName).Distinct());
                rows.Add(new TreeRow
                {
                    Item = effect,
                    Text = effect.Name,
                    Depth = 1,
                    Icon = Icons.Play,
                    IconColor = resolved ? Theme.Green : Theme.Error,
                    Right = resources.Length > 28 ? resources[..27] + "…" : resources,
                    Tooltip = resolved ? resources : $"{resources}\nSome resources are not defined in either ptcl file.",
                });
            }
        }
        return rows;
    }

    private void DrawTextureGrid(EffectCatalog catalog)
    {
        var textures = catalog.Resources.SelectMany(r => r.Textures).Where(t => Matches(t.Name)).ToList();
        Widgets.TextDim($"{textures.Count} textures");

        ImGui.BeginChild("texture_grid", Vector2.Zero, false);
        float cell = Widgets.S(92);
        float gap = Widgets.S(8);
        float labelH = ImGui.GetTextLineHeight() + Widgets.S(4);
        float avail = ImGui.GetContentRegionAvail().X;
        int columns = Math.Max(1, (int)((avail + gap) / (cell + gap)));
        cell = (avail - gap * (columns - 1)) / columns;
        float rowH = cell + labelH + gap;
        int rowCount = (textures.Count + columns - 1) / columns;

        if (_pendingScrollItem is TextureEntry target)
        {
            int idx = textures.IndexOf(target);
            if (idx >= 0)
                ImGui.SetScrollY(MathF.Max(0, idx / columns * rowH - ImGui.GetWindowHeight() * 0.35f));
            _pendingScrollItem = null;
        }

        float scrollY = ImGui.GetScrollY();
        int firstRow = Math.Max(0, (int)(scrollY / rowH) - 1);
        int lastRow = Math.Min(rowCount, (int)((scrollY + ImGui.GetWindowHeight()) / rowH) + 2);
        var dl = ImGui.GetWindowDrawList();

        for (int r = firstRow; r < lastRow; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                int i = r * columns + c;
                if (i >= textures.Count) break;
                var tex = textures[i];
                ImGui.SetCursorPos(new Vector2(c * (cell + gap), r * rowH));
                var p = ImGui.GetCursorScreenPos();
                ImGui.PushID(i);
                bool clicked = ImGui.InvisibleButton("tex", new Vector2(cell, cell + labelH));
                bool hovered = ImGui.IsItemHovered();
                ImGui.PopID();

                bool selected = ReferenceEquals(_ctx.State.Selected, tex);
                var max = p + new Vector2(cell, cell);
                Widgets.Checkerboard(p, max, Widgets.S(8));
                var gpu = _ctx.Textures.Get(tex, thumbnail: true, out var error);
                if (gpu != null)
                {
                    var size = Widgets.Fit(tex.Width, tex.Height, new Vector2(cell - Widgets.S(8), cell - Widgets.S(8)));
                    var imgMin = p + (new Vector2(cell, cell) - size) * 0.5f;
                    dl.AddImage(gpu.ImGuiId, imgMin, imgMin + size);
                }
                else
                {
                    string msg = error != null ? "n/a" : "…";
                    dl.AddText(p + new Vector2(Widgets.S(6), Widgets.S(6)), Theme.U32(Theme.TextFaint), msg);
                }
                if (tex.Resource?.Source == PtclSource.Patch)
                    dl.AddCircleFilled(new Vector2(max.X - Widgets.S(8), p.Y + Widgets.S(8)), Widgets.S(4), Theme.U32(Theme.Gold));
                uint border = Theme.U32(selected ? Theme.Accent : hovered ? Theme.FrameActive : Theme.Border);
                dl.AddRect(p, max, border, Widgets.S(4), ImDrawCornerFlags.All, selected ? Widgets.S(2) : 1);

                string label = tex.Name;
                dl.PushClipRect(new Vector2(p.X, max.Y), new Vector2(max.X, max.Y + labelH), true);
                dl.AddText(new Vector2(p.X + Widgets.S(2), max.Y + Widgets.S(3)), Theme.U32(selected ? Theme.Text : Theme.TextDim), label);
                dl.PopClipRect();

                if (hovered)
                    Widgets.Tooltip($"{tex.Name}\n{tex.Width}×{tex.Height} · {tex.Format.Name} · {tex.MipCount} mips\n{ItemInfo.SourceLabel(tex.Resource!)} · used by {_ctx.Catalog.GetTextureUsers(tex).Count} emitters");
                if (clicked)
                    _ctx.State.Select(tex);
            }
        }
        ImGui.SetCursorPos(new Vector2(0, rowCount * rowH));
        ImGui.Dummy(new Vector2(1, 1));
        ImGui.EndChild();
    }

    private void DrawPrimitiveList(EffectCatalog catalog)
    {
        var key = (_tab, _search, _setFilter, 0);
        if (_rows == null || _rowsKey != key)
        {
            _rows = catalog.Resources.SelectMany(r => r.Primitives)
                .Where(p => Matches(p.Name))
                .Select(p => new TreeRow
                {
                    Item = p,
                    Text = p.Name,
                    Icon = Icons.Globe,
                    IconColor = Theme.Blue,
                    Right = catalog.GetPrimitiveUsers(p).Count.ToString(),
                    Chip = p.Resource.Source == PtclSource.Patch ? ("PATCH", Theme.Gold) : p.Kind == PrimitiveKind.Legacy ? ("PRIM", Theme.TextDim) : null,
                    Tooltip = $"{p.Kind} primitive · id 0x{p.Id:X16}\nUsed by {catalog.GetPrimitiveUsers(p).Count} emitters",
                })
                .ToList();
            _rowsKey = key;
        }
        Widgets.TextDim($"{_rows.Count} primitives");
        if (_pendingScrollItem != null)
        {
            _scrollToRow = _rows.FindIndex(r => r.Item.Equals(_pendingScrollItem));
            _pendingScrollItem = null;
        }
        var result = TreeList.Draw("prims", _rows, _ctx.State.Selected, _search, ref _scrollToRow);
        if (result.Clicked != null)
            _ctx.State.Select(result.Clicked);
    }

    /// <summary>When something outside the browser selects an item, switch tab, expand its parents and scroll to it.</summary>
    private void HandleReveal(EffectCatalog catalog)
    {
        var item = _ctx.State.RevealRequest;
        if (item == null)
            return;
        _ctx.State.RevealRequest = null;

        Tab tab;
        switch (item)
        {
            case EmitterSetNode:
                tab = Tab.Sets;
                break;
            case EmitterNode emitter:
                tab = Tab.Sets;
                _expanded.Add(emitter.Set);
                for (var p = emitter.Parent; p != null; p = p.Parent)
                    _expanded.Add(p);
                break;
            case ActorEffectTable:
                tab = Tab.Actors;
                break;
            case ActorEffect effect:
                tab = Tab.Actors;
                _expanded.Add(effect.Owner);
                break;
            case TextureEntry:
                tab = Tab.Textures;
                break;
            case PrimitiveEntry:
                tab = Tab.Primitives;
                break;
            default:
                return;
        }
        if (tab != _tab)
        {
            _tab = tab;
            _forceTab = tab;
        }
        // Clear a search that would hide the item.
        if (_search.Length > 0 && !Matches(ItemInfo.Label(item)) && item is not EmitterNode and not ActorEffect)
            _search = "";
        _rows = null;
        _pendingScrollItem = item;
    }
}
