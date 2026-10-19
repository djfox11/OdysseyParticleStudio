using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Ryujinx.Graphics.Shader;
using Ryujinx.Graphics.Shader.Translation;
using ShaderLibrary;

namespace OdysseyParticleStudio.Vfx.Shaders;

public enum ShaderStageKind
{
    Vertex,
    Fragment,
    Geometry,
    Compute,
}

public enum ReflectionKind
{
    Input,
    Output,
    Sampler,
    UniformBlock,
    StorageBuffer,
}

/// <summary>A resource named in BNSH reflection data, with its binding location for one stage.</summary>
public sealed record ReflectionSymbol(ReflectionKind Kind, string Name, int Location, string GlslName);

public sealed class TranslatedStage
{
    public required ShaderStageKind Stage { get; init; }

    /// <summary>GLSL exactly as produced by the Ryujinx translator.</summary>
    public required string RawGlsl { get; init; }

    /// <summary>GLSL with translator register names replaced by reflection names where known.</summary>
    public required string AnnotatedGlsl { get; init; }

    public required IReadOnlyList<ReflectionSymbol> Symbols { get; init; }
    public required int ByteCodeSize { get; init; }

    /// <summary>
    /// Constants compiled into the shader binary, read by the translated code as constant buffer 1
    /// (<c>vp_c1</c>/<c>fp_c1</c>). Empty when the stage has none.
    /// </summary>
    public byte[] Constants { get; init; } = [];
    public string? Error { get; init; }
}

public sealed class TranslatedProgram
{
    public required int VariationIndex { get; init; }
    public required bool IsCompute { get; init; }
    public required IReadOnlyList<TranslatedStage> Stages { get; init; }
    public TimeSpan TranslateTime { get; init; }

    public TranslatedStage? GetStage(ShaderStageKind stage) => Stages.FirstOrDefault(s => s.Stage == stage);
}

/// <summary>
/// Translates nn::gfx BNSH (Maxwell SASS) programs to GLSL via Ryujinx.Graphics.Shader, and annotates the
/// output with names from the BNSH reflection tables. Name mapping follows ShaderLibrary's ShaderExtract.
/// </summary>
public static partial class ShaderTranslator
{
    /// <summary>nn::gfx shader code starts with a 0x30-byte header before the Maxwell instructions.</summary>
    private const int ByteCodeHeaderSize = 0x30;

    /// <summary>
    /// Identifies the code that turns bytecode into GLSL (this assembly and the translator). It changes whenever either
    /// is rebuilt with different content (builds are deterministic), so caches of translated output can key on it.
    /// </summary>
    public static string BuildStamp { get; } =
        $"{typeof(ShaderTranslator).Assembly.ManifestModule.ModuleVersionId}|{typeof(Translator).Assembly.ManifestModule.ModuleVersionId}";

    private static readonly object TranslatorLock = new();
    private static readonly ConcurrentDictionary<(PtclResource, int, bool), TranslatedProgram> Cache = new();

    public static TranslatedProgram TranslateCached(PtclResource resource, int variationIndex, bool compute = false) =>
        Cache.GetOrAdd((resource, variationIndex, compute), key =>
        {
            var variation = compute ? key.Item1.GetComputeShaderVariation(key.Item2) : key.Item1.GetShaderVariation(key.Item2);
            if (variation == null)
                throw new ArgumentOutOfRangeException(nameof(variationIndex), $"No {(compute ? "compute " : "")}shader variation {key.Item2}.");
            return Translate(variation, key.Item2, compute);
        });

    public static TranslatedProgram Translate(BnshFile.ShaderVariation variation, int variationIndex, bool compute)
    {
        var started = DateTime.UtcNow;
        var program = variation.BinaryProgram;
        var stages = new List<TranslatedStage>();

        void Add(ShaderStageKind kind, BnshFile.ShaderCode? code, BnshFile.ShaderReflectionData? reflection)
        {
            if (code?.ByteCode is { Length: > ByteCodeHeaderSize })
                stages.Add(TranslateStage(kind, code, reflection));
        }

        if (compute)
        {
            Add(ShaderStageKind.Compute, program.ComputeShader, program.ComputeShaderReflection);
        }
        else
        {
            Add(ShaderStageKind.Vertex, program.VertexShader, program.VertexShaderReflection);
            Add(ShaderStageKind.Geometry, program.GeometryShader, program.GeometryShaderReflection);
            Add(ShaderStageKind.Fragment, program.FragmentShader, program.FragmentShaderReflection);
        }

        return new TranslatedProgram
        {
            VariationIndex = variationIndex,
            IsCompute = compute,
            Stages = stages,
            TranslateTime = DateTime.UtcNow - started,
        };
    }

    private static TranslatedStage TranslateStage(ShaderStageKind kind, BnshFile.ShaderCode code, BnshFile.ShaderReflectionData? reflection)
    {
        string prefix = kind switch
        {
            ShaderStageKind.Vertex => "vp",
            ShaderStageKind.Fragment => "fp",
            ShaderStageKind.Geometry => "gp",
            _ => "cp",
        };
        var symbols = reflection != null ? CollectSymbols(reflection, prefix, kind) : [];

        string raw;
        try
        {
            var byteCode = code.ByteCode.AsSpan(ByteCodeHeaderSize).ToArray();
            TranslatorFixups.EnsureApplied();
            var options = new TranslationOptions(TargetLanguage.Glsl, TargetApi.OpenGL, TranslationFlags.None);
            lock (TranslatorLock)
                raw = Translator.CreateContext(0, new CodeAccessor(byteCode), options).Translate().Code;
        }
        catch (Exception ex)
        {
            return new TranslatedStage
            {
                Stage = kind,
                RawGlsl = "",
                AnnotatedGlsl = "",
                Symbols = symbols,
                ByteCodeSize = code.ByteCode.Length,
                Error = $"{ex.GetType().Name}: {ex.Message}",
            };
        }

        return new TranslatedStage
        {
            Stage = kind,
            RawGlsl = raw,
            AnnotatedGlsl = Annotate(raw, symbols),
            Symbols = symbols,
            ByteCodeSize = code.ByteCode.Length,
            Constants = ExtractConstants(code),
        };
    }

    private static List<ReflectionSymbol> CollectSymbols(BnshFile.ShaderReflectionData reflection, string prefix, ShaderStageKind kind)
    {
        var symbols = new List<ReflectionSymbol>();

        foreach (var name in KeysOf(reflection.Samplers?.Keys))
        {
            int loc = reflection.GetSamplerLocation(name);
            if (loc >= 0)
                symbols.Add(new(ReflectionKind.Sampler, name, loc, $"{prefix}_t_tcb_{loc * 2 + 8:X}"));
        }
        foreach (var name in KeysOf(reflection.ConstantBuffers?.Keys))
        {
            int loc = reflection.GetConstantBufferLocation(name);
            if (loc >= 0)
                symbols.Add(new(ReflectionKind.UniformBlock, name, loc, $"{prefix}_c{loc + 3}"));
        }
        foreach (var name in KeysOf(reflection.UnorderedAccessBuffers?.Keys))
            symbols.Add(new(ReflectionKind.StorageBuffer, name, -1, ""));

        // Fragment-stage inputs are varyings whose names live on the vertex side, so only map vertex inputs.
        if (kind is ShaderStageKind.Vertex)
        {
            foreach (var name in KeysOf(reflection.Inputs?.Keys))
            {
                int loc = reflection.GetInputLocation(name);
                if (loc >= 0)
                    symbols.Add(new(ReflectionKind.Input, name, loc, $"in_attr{loc}"));
            }
        }
        if (kind is ShaderStageKind.Fragment)
        {
            foreach (var name in KeysOf(reflection.Outputs?.Keys))
            {
                int loc = reflection.GetOutputLocation(name);
                if (loc >= 0)
                    symbols.Add(new(ReflectionKind.Output, name, loc, $"out_attr{loc}"));
            }
        }
        return symbols.OrderBy(s => s.Kind).ThenBy(s => s.Location).ToList();
    }

    /// <summary>
    /// The NVN control section records where the compiled-in constants live in the bytecode: at offset 1776
    /// it holds a u64, the program size, the constant buffer size and its offset (see ShaderLibrary's ControlShader).
    /// </summary>
    private static byte[] ExtractConstants(BnshFile.ShaderCode code)
    {
        var control = code.ControlCode;
        if (control == null || control.Length < 1776 + 20)
            return [];
        uint size = BitConverter.ToUInt32(control, 1776 + 12);
        uint offset = BitConverter.ToUInt32(control, 1776 + 16);
        if (size == 0 || offset + size > code.ByteCode.Length)
            return [];
        return code.ByteCode.AsSpan((int)offset, (int)size).ToArray();
    }

    private static IEnumerable<string> KeysOf(IEnumerable<string>? keys) => keys ?? [];

    private static string Annotate(string glsl, IReadOnlyList<ReflectionSymbol> symbols)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in symbols)
        {
            if (s.GlslName.Length == 0 || !IsIdentifier(s.Name))
                continue;
            map.TryAdd(s.GlslName, s.Name);
            if (s.Kind == ReflectionKind.UniformBlock)
                map.TryAdd("_" + s.GlslName, "_" + s.Name); // block type name; the instance is GlslName itself
        }
        if (map.Count == 0)
            return glsl;

        return IdentifierRegex().Replace(glsl, m => map.TryGetValue(m.Value, out var name) ? name : m.Value);
    }

    private static bool IsIdentifier(string name) => name.Length > 0 && !char.IsDigit(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    [GeneratedRegex(@"\b[A-Za-z_][A-Za-z0-9_]*\b")]
    private static partial Regex IdentifierRegex();

    private sealed class CodeAccessor(byte[] code) : IGpuAccessor
    {
        public ReadOnlySpan<ulong> GetCode(ulong address, int minimumSize) =>
            MemoryMarshal.Cast<byte, ulong>(new ReadOnlySpan<byte>(code)[(int)address..]);
    }
}
