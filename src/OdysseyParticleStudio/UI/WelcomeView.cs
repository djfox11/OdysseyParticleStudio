using System.Numerics;
using System.Windows.Forms;
using ImGuiNET;

namespace OdysseyParticleStudio.UI;

/// <summary>Shown until a romfs is loaded: asks for the dump location and shows load progress.</summary>
public sealed class WelcomeView(AppState state)
{
    private string _path = state.Config.RomFsPath ?? "";

    public void Draw(Vector2 areaMin, Vector2 areaSize)
    {
        float width = MathF.Min(Widgets.S(600), areaSize.X - Widgets.S(40));
        float height = Widgets.S(state.Status == LoadStatus.Loading ? 200 : 290);
        ImGui.SetCursorScreenPos(areaMin + (areaSize - new Vector2(width, height)) * 0.5f);

        if (Widgets.BeginCard("welcome", new Vector2(width, height), scroll: false))
        {
            ImGui.Dummy(new Vector2(0, Widgets.S(6)));
            ImGui.PushFont(Fonts.Heading);
            Widgets.TextColored(Theme.Accent, Icons.Layers);
            ImGui.SameLine();
            ImGui.TextUnformatted("Odyssey Particle Studio");
            ImGui.PopFont();
            Widgets.TextDim("Browse and inspect Super Mario Odyssey's particle effects.");
            ImGui.Dummy(new Vector2(0, Widgets.S(10)));

            if (state.Status == LoadStatus.Loading)
            {
                Widgets.Spinner(10, Theme.Accent);
                ImGui.SameLine();
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + Widgets.S(2));
                ImGui.TextUnformatted(state.StatusMessage);
                ImGui.Dummy(new Vector2(0, Widgets.S(6)));
                Widgets.TextWrappedDim("Decompressing and parsing the 160 MB effect archive takes a few seconds.");
            }
            else
            {
                Widgets.TextWrappedDim("Point this at your own SMO romfs dump (the folder containing EffectData, ObjectData, …). Nothing is copied out of it.");
                ImGui.Dummy(new Vector2(0, Widgets.S(6)));
                ImGui.SetNextItemWidth(-Widgets.S(100));
                bool enter = ImGuiExt.InputTextWithHint("##romfs", @"D:\Dumps\Super Mario Odyssey\romfs", ref _path, 1024, ImGuiInputTextFlags.EnterReturnsTrue);
                ImGui.SameLine();
                if (ImGui.Button(Icons.With(Icons.Folder, "Browse…"), new Vector2(-1, 0)))
                    Browse();
                ImGui.Dummy(new Vector2(0, Widgets.S(4)));

                ImGui.PushStyleColor(ImGuiCol.Button, Theme.Accent);
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.AccentHover);
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, Theme.Accent);
                if (ImGui.Button("Load effects", new Vector2(Widgets.S(140), 0)) || enter)
                    state.BeginLoad(_path);
                ImGui.PopStyleColor(3);

                if (state.LoadError != null)
                {
                    ImGui.Dummy(new Vector2(0, Widgets.S(6)));
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.Error);
                    ImGui.PushTextWrapPos(0);
                    ImGui.TextUnformatted(Icons.With(Icons.Warning, state.LoadError));
                    ImGui.PopTextWrapPos();
                    ImGui.PopStyleColor();
                }
            }
        }
        ImGui.EndChild();
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Select the Super Mario Odyssey romfs folder",
            UseDescriptionForTitle = true,
            InitialDirectory = Directory.Exists(_path) ? _path : "",
        };
        if (dialog.ShowDialog() == DialogResult.OK)
        {
            _path = dialog.SelectedPath;
            state.BeginLoad(_path);
        }
    }
}
