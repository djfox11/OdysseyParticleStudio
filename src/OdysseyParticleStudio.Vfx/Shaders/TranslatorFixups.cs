using System.Reflection;
using Ryujinx.Graphics.Shader.Translation;

namespace OdysseyParticleStudio.Vfx.Shaders;

/// <summary>
/// Corrections to the bundled Ryujinx.Graphics.Shader build, applied at runtime (the DLL itself is unmodified).
/// </summary>
internal static class TranslatorFixups
{
    private static readonly object Lock = new();
    private static bool _applied;

    /// <summary>Why the fix-up could not be applied, or null when it was (or has not run yet).</summary>
    public static string? Error { get; private set; }

    /// <summary>
    /// The bundled GLSL backend registers <c>Negate</c> as a "special" instruction printed as <c>0.0 - x</c>, and
    /// its precedence check never parenthesises special instructions: neither the negated operand
    /// (<c>-(a + b)</c> prints as <c>0.0 - a + b</c>) nor the negation inside a tighter operator
    /// (<c>a * -b</c> prints as <c>a * 0.0 - b</c>). The output is ambiguous, so it can't be repaired as text.
    /// Re-register Negate as upstream Ryujinx does — a unary <c>-</c> operator with precedence 0 — so the
    /// generator's own precedence rules bracket it correctly.
    /// </summary>
    public static void EnsureApplied()
    {
        lock (Lock)
        {
            if (_applied)
                return;
            _applied = true;
            try
            {
                var assembly = typeof(Translator).Assembly;
                var helper = assembly.GetType("Ryujinx.Graphics.Shader.CodeGen.Glsl.Instructions.InstGenHelper", throwOnError: true)!;
                var infoType = assembly.GetType("Ryujinx.Graphics.Shader.CodeGen.Glsl.Instructions.InstInfo", throwOnError: true)!;
                var instType = assembly.GetType("Ryujinx.Graphics.Shader.CodeGen.Glsl.Instructions.InstType", throwOnError: true)!;
                var instruction = assembly.GetType("Ryujinx.Graphics.Shader.IntermediateRepresentation.Instruction", throwOnError: true)!;

                var table = (Array)helper.GetField("_infoTable", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                int negate = Convert.ToInt32(Enum.Parse(instruction, "Negate"));
                object opUnary = Enum.Parse(instType, "OpUnary");
                table.SetValue(Activator.CreateInstance(infoType, opUnary, "-", 0), negate);
            }
            catch (Exception ex)
            {
                Error = $"Could not patch the shader translator's negation printing: {ex.Message}";
            }
        }
    }
}
