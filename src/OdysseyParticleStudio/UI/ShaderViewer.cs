using System.Numerics;
using System.Windows.Forms;
using ImGuiNET;
using OdysseyParticleStudio.Vfx;
using OdysseyParticleStudio.Vfx.Shaders;

namespace OdysseyParticleStudio.UI;

/// <summary>Shows an emitter's shader programs (BNSH → GLSL via Ryujinx) with reflection names and resources.</summary>
public sealed class ShaderViewer(UiContext ctx)
{
    private sealed record ProgramRef(string Label, PtclResource Resource, int Index, bool Compute);

    private readonly Dictionary<(PtclResource, int, bool), Task<TranslatedProgram>> _jobs = new();
    private readonly CodeView _code = new();
    private int _programIndex;
    private int _stageIndex;
    private EmitterNode? _emitter;

    public void Draw(EmitterNode emitter)
    {
        if (!ReferenceEquals(emitter, _emitter))
        {
            _emitter = emitter;
            _programIndex = 0;
            _stageIndex = 0;
        }

        var programs = ProgramsOf(emitter);
        if (programs.Count == 0)
        {
            Widgets.TextWrappedDim("This emitter references no valid shader variation.");
            return;
        }
        _programIndex = Math.Clamp(_programIndex, 0, programs.Count - 1);

        // Program picker
        ImGui.SetNextItemWidth(Widgets.S(260));
        if (ImGui.BeginCombo("##program", programs[_programIndex].Label))
        {
            for (int i = 0; i < programs.Count; i++)
                if (ImGui.Selectable(programs[i].Label, i == _programIndex))
                {
                    _programIndex = i;
                    _stageIndex = 0;
                }
            ImGui.EndCombo();
        }

        var program = programs[_programIndex];
        var job = GetJob(program);
        ImGui.SameLine(0, Widgets.S(12));
        bool annotated = ctx.State.Config.ShowAnnotatedShaders;
        if (ImGui.Checkbox("Reflection names", ref annotated))
        {
            ctx.State.Config.ShowAnnotatedShaders = annotated;
            ctx.State.Config.Save();
        }
        if (ImGui.IsItemHovered())
            Widgets.Tooltip("Replace translator register names (fp_c9, in_attr0, …) with the names from the BNSH reflection tables.");

        int users = ctx.Catalog.GetShaderUsers(program.Resource, program.Index).Count;
        if (!program.Compute)
        {
            ImGui.SameLine(0, Widgets.S(12));
            Widgets.TextDim($"used by {users} emitter{(users == 1 ? "" : "s")}");
        }

        if (!job.IsCompleted)
        {
            Widgets.Spinner(8, Theme.Accent);
            ImGui.SameLine();
            Widgets.TextDim("Translating Maxwell bytecode…");
            return;
        }
        if (job.IsFaulted)
        {
            Widgets.TextColored(Theme.Error, job.Exception?.GetBaseException().Message ?? "Translation failed.");
            return;
        }

        var translated = job.Result;
        if (translated.Stages.Count == 0)
        {
            Widgets.TextDim("No shader stages in this variation.");
            return;
        }
        _stageIndex = Math.Clamp(_stageIndex, 0, translated.Stages.Count - 1);
        var labels = translated.Stages.Select(s => $"{s.Stage}##stage{s.Stage}").ToList();
        _stageIndex = ImGuiExt.Tabs("stages", labels, _stageIndex);
        var stage = translated.Stages[_stageIndex];

        if (stage.Error != null)
        {
            Widgets.TextColored(Theme.Error, $"Translation failed: {stage.Error}");
            return;
        }

        string text = annotated ? stage.AnnotatedGlsl : stage.RawGlsl;
        if (ImGui.Button(Icons.With(Icons.Copy, "Copy")))
            ImGui.SetClipboardText(text);
        ImGui.SameLine();
        if (ImGui.Button(Icons.With(Icons.Save, "Save…")))
            SaveToFile(text, $"{emitter.Set.Name}_{emitter.Name}_{program.Index}.{(stage.Stage == ShaderStageKind.Fragment ? "frag" : stage.Stage == ShaderStageKind.Compute ? "comp" : "vert")}");
        ImGui.SameLine(0, Widgets.S(12));
        Widgets.TextDim($"{stage.ByteCodeSize:N0} bytes of bytecode · {text.Count(c => c == '\n'):N0} lines · {translated.TranslateTime.TotalMilliseconds:0} ms");

        // Code on the left, reflection table on the right.
        float tableW = MathF.Min(Widgets.S(320), ImGui.GetContentRegionAvail().X * 0.38f);
        ImGui.BeginChild("code_area", new Vector2(-tableW - Widgets.S(8), 0), false);
        _code.Draw("code", text, stage.Symbols.Select(s => s.Name).ToHashSet());
        ImGui.EndChild();
        ImGui.SameLine(0, Widgets.S(8));
        ImGui.BeginChild("reflection", Vector2.Zero, false);
        DrawReflection(stage);
        ImGui.EndChild();
    }

    private static void DrawReflection(TranslatedStage stage)
    {
        Widgets.SectionLabel("Reflection");
        foreach (var group in stage.Symbols.GroupBy(s => s.Kind))
        {
            ImGui.Dummy(new Vector2(0, Widgets.S(2)));
            Widgets.TextColored(Theme.TextDim, group.Key switch
            {
                ReflectionKind.Input => "Vertex inputs",
                ReflectionKind.Output => "Outputs",
                ReflectionKind.Sampler => "Samplers",
                ReflectionKind.UniformBlock => "Uniform blocks",
                _ => "Storage buffers",
            });
            foreach (var s in group)
            {
                Widgets.TextColored(Theme.Teal, s.Name);
                if (ImGui.IsItemHovered())
                    Widgets.Tooltip($"{s.Kind} · location {s.Location}\nGLSL: {s.GlslName}");
                if (s.Location >= 0)
                {
                    ImGui.SameLine();
                    Widgets.TextDim($"@{s.Location}");
                }
            }
        }
        if (stage.Symbols.Count == 0)
            Widgets.TextDim("No reflection data.");
    }

    private Task<TranslatedProgram> GetJob(ProgramRef program)
    {
        var key = (program.Resource, program.Index, program.Compute);
        if (!_jobs.TryGetValue(key, out var job))
        {
            job = Task.Run(() => ShaderTranslator.TranslateCached(program.Resource, program.Index, program.Compute));
            _jobs[key] = job;
            ctx.Track(job);
        }
        return job;
    }

    private static List<ProgramRef> ProgramsOf(EmitterNode emitter)
    {
        var resource = emitter.Set.Resource;
        var refs = emitter.Data.ShaderReferences;
        var list = new List<ProgramRef>();
        bool Valid(int i) => i >= 0 && i < resource.ShaderVariationCount;

        if (Valid(refs.ShaderIndex))
            list.Add(new ProgramRef($"Main · variation #{refs.ShaderIndex}", resource, refs.ShaderIndex, false));
        if (Valid(refs.UserShaderIndex1) && refs.UserShaderIndex1 != refs.ShaderIndex)
            list.Add(new ProgramRef($"User 1 · variation #{refs.UserShaderIndex1}", resource, refs.UserShaderIndex1, false));
        if (refs.UserShaderIndex2 > 0 && Valid(refs.UserShaderIndex2) && refs.UserShaderIndex2 != refs.ShaderIndex)
            list.Add(new ProgramRef($"User 2 · variation #{refs.UserShaderIndex2}", resource, refs.UserShaderIndex2, false));
        if (refs.ComputeShaderIndex >= 0 && refs.ComputeShaderIndex < resource.ComputeShaderVariationCount)
            list.Add(new ProgramRef($"Compute · variation #{refs.ComputeShaderIndex}", resource, refs.ComputeShaderIndex, true));
        return list;
    }

    private static void SaveToFile(string text, string suggestedName)
    {
        using var dialog = new SaveFileDialog
        {
            FileName = suggestedName,
            Filter = "GLSL source|*.vert;*.frag;*.comp;*.glsl|All files|*.*",
        };
        if (dialog.ShowDialog() == DialogResult.OK)
            File.WriteAllText(dialog.FileName, text);
    }
}
