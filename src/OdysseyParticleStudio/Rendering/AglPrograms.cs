using System.Numerics;
using System.Runtime.InteropServices;
using OdysseyParticleStudio.Formats;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Vfx.Shaders;
using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>A uniform block's layout as GL reports it (std140): member offsets and array strides by name.</summary>
public sealed class AglBlockLayout
{
    public required string Name { get; init; }
    public required int Size { get; init; }
    public required IReadOnlyDictionary<string, (int Offset, int ArrayStride)> Members { get; init; }
}

/// <summary>CPU copy of a uniform block, filled by member name and uploaded to its own buffer.</summary>
public sealed class AglUniformBlock : IDisposable
{
    private readonly byte[] _data;
    private bool _dirty = true;

    public AglBlockLayout Layout { get; }
    public int Buffer { get; } = GL.GenBuffer();

    public AglUniformBlock(AglBlockLayout layout)
    {
        Layout = layout;
        _data = new byte[Math.Max(16, layout.Size)];
        GL.BindBuffer(BufferTarget.UniformBuffer, Buffer);
        GL.BufferData(BufferTarget.UniformBuffer, _data.Length, IntPtr.Zero, BufferUsageHint.DynamicDraw);
        GL.BindBuffer(BufferTarget.UniformBuffer, 0);
    }

    /// <summary>Whether the block has the member (programs drop unused ones; setting those is a no-op).</summary>
    public bool Has(string member) => Layout.Members.ContainsKey(member);

    public void Set(string member, float value, int index = 0) => Write(member, index, MemoryMarshal.AsBytes(new ReadOnlySpan<float>(in value)));
    public void Set(string member, int value, int index = 0) => Write(member, index, MemoryMarshal.AsBytes(new ReadOnlySpan<int>(in value)));
    public void Set(string member, Vector2 value, int index = 0) => Write(member, index, MemoryMarshal.AsBytes(new ReadOnlySpan<Vector2>(in value)));
    public void Set(string member, Vector3 value, int index = 0) => Write(member, index, MemoryMarshal.AsBytes(new ReadOnlySpan<Vector3>(in value)));
    public void Set(string member, Vector4 value, int index = 0) => Write(member, index, MemoryMarshal.AsBytes(new ReadOnlySpan<Vector4>(in value)));

    /// <summary>Replaces the whole block with bytes already in its std140 layout (e.g. cMdlEnvView from MaterialUniforms).</summary>
    public void SetBytes(ReadOnlySpan<byte> bytes)
    {
        bytes[..Math.Min(bytes.Length, _data.Length)].CopyTo(_data);
        _dirty = true;
    }

    /// <summary>A <c>vec4 name[n]</c> member holding matrix rows (sead/agl row-major convention).</summary>
    public void SetRows(string member, ReadOnlySpan<Vector4> rows)
    {
        for (int i = 0; i < rows.Length; i++)
            Set(member, rows[i], i);
    }

    private void Write(string member, int index, ReadOnlySpan<byte> bytes)
    {
        if (!Layout.Members.TryGetValue(member, out var m))
            return;
        int offset = m.Offset + index * m.ArrayStride;
        if (offset < 0 || offset + bytes.Length > _data.Length)
            return;
        bytes.CopyTo(_data.AsSpan(offset));
        _dirty = true;
    }

    /// <summary>Uploads pending changes and binds the buffer to <paramref name="binding"/>.</summary>
    public void Bind(int binding)
    {
        if (_dirty)
        {
            GL.BindBuffer(BufferTarget.UniformBuffer, Buffer);
            GL.BufferSubData(BufferTarget.UniformBuffer, IntPtr.Zero, _data.Length, _data);
            GL.BindBuffer(BufferTarget.UniformBuffer, 0);
            _dirty = false;
        }
        GL.BindBufferBase(BufferRangeTarget.UniformBuffer, binding, Buffer);
    }

    public void Dispose() => GL.DeleteBuffer(Buffer);
}

/// <summary>
/// One compiled variation of an agl program (from <see cref="AglShaderArchive"/> source). Uniform blocks and samplers are
/// found by name through GL introspection: blocks keep their explicit bindings (the sources' BINDING_UBO_* layout), and
/// blocks or samplers left at the default 0 get unused binding points so they can't collide.
/// </summary>
public sealed class AglGLProgram : IDisposable
{
    private readonly Dictionary<string, (int Binding, AglBlockLayout Layout)> _blocks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _samplers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _uniforms = new(StringComparer.Ordinal);

    public int Handle { get; }
    public string Name { get; }

    public AglGLProgram(string name, string vertexSource, string fragmentSource)
    {
        Name = name;
        int vs = Compile(ShaderType.VertexShader, vertexSource, name);
        int fs;
        try { fs = Compile(ShaderType.FragmentShader, fragmentSource, name); }
        catch { GL.DeleteShader(vs); throw; }
        Handle = GL.CreateProgram();
        GL.AttachShader(Handle, vs);
        GL.AttachShader(Handle, fs);
        GL.LinkProgram(Handle);
        GL.GetProgram(Handle, GetProgramParameterName.LinkStatus, out int linked);
        GL.DetachShader(Handle, vs);
        GL.DetachShader(Handle, fs);
        GL.DeleteShader(vs);
        GL.DeleteShader(fs);
        if (linked == 0)
        {
            string log = GL.GetProgramInfoLog(Handle);
            GL.DeleteProgram(Handle);
            throw new InvalidOperationException($"{name}: link failed: {log}");
        }
        Reflect();
    }

    public IEnumerable<AglBlockLayout> Blocks => _blocks.Values.Select(b => b.Layout);
    public AglBlockLayout? Block(string name) => _blocks.TryGetValue(name, out var b) ? b.Layout : null;

    public void Use() => GL.UseProgram(Handle);

    /// <summary>Binds a block's buffer if the program uses the block.</summary>
    public void Bind(string blockName, AglUniformBlock block)
    {
        if (_blocks.TryGetValue(blockName, out var b))
            block.Bind(b.Binding);
    }

    /// <summary>Binds a texture to a sampler by name (no-op if the program doesn't use it).</summary>
    public void BindTexture(string samplerName, TextureTarget target, int texture, int sampler = 0)
    {
        if (!_samplers.TryGetValue(samplerName, out int unit))
            return;
        GL.ActiveTexture(TextureUnit.Texture0 + unit);
        GL.BindTexture(target, texture);
        GL.BindSampler(unit, sampler);
    }

    public bool HasSampler(string name) => _samplers.ContainsKey(name);

    /// <summary>A plain (non-block) uniform's location, or −1.</summary>
    public int Uniform(string name)
    {
        if (!_uniforms.TryGetValue(name, out int location))
            _uniforms[name] = location = GL.GetUniformLocation(Handle, name);
        return location;
    }

    private void Reflect()
    {
        GL.GetProgram(Handle, GetProgramParameterName.ActiveUniformBlocks, out int blockCount);
        var used = new HashSet<int>();
        var unassigned = new List<(int Index, string Name)>();
        for (int i = 0; i < blockCount; i++)
        {
            string name = GL.GetActiveUniformBlockName(Handle, i);
            GL.GetActiveUniformBlock(Handle, i, ActiveUniformBlockParameter.UniformBlockBinding, out int binding);
            GL.GetActiveUniformBlock(Handle, i, ActiveUniformBlockParameter.UniformBlockDataSize, out int size);
            GL.GetActiveUniformBlock(Handle, i, ActiveUniformBlockParameter.UniformBlockActiveUniforms, out int memberCount);
            var indices = new int[memberCount];
            GL.GetActiveUniformBlock(Handle, i, ActiveUniformBlockParameter.UniformBlockActiveUniformIndices, indices);
            var offsets = new int[memberCount];
            var strides = new int[memberCount];
            if (memberCount > 0)
            {
                GL.GetActiveUniforms(Handle, memberCount, indices, ActiveUniformParameter.UniformOffset, offsets);
                GL.GetActiveUniforms(Handle, memberCount, indices, ActiveUniformParameter.UniformArrayStride, strides);
            }
            var members = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            for (int m = 0; m < memberCount; m++)
            {
                string memberName = GL.GetActiveUniformName(Handle, indices[m]);
                if (memberName.EndsWith("[0]", StringComparison.Ordinal))
                    memberName = memberName[..^3];
                members[memberName] = (offsets[m], strides[m]);
            }
            var layout = new AglBlockLayout { Name = name, Size = size, Members = members };
            _blocks[name] = (binding, layout);
            if (binding == 0) unassigned.Add((i, name));
            else used.Add(binding);
        }
        // Blocks without an explicit binding (all at 0): give each its own point, keeping one at 0 if nothing else has it.
        int next = 16;
        foreach (var (index, name) in unassigned.Skip(used.Contains(0) ? 0 : 1))
        {
            while (used.Contains(next)) next++;
            GL.UniformBlockBinding(Handle, index, next);
            _blocks[name] = (next, _blocks[name].Layout);
            used.Add(next++);
        }

        GL.GetProgram(Handle, GetProgramParameterName.ActiveUniforms, out int uniformCount);
        GL.UseProgram(Handle);
        var units = new HashSet<int>();
        var atZero = new List<(string Name, int Location)>();
        for (int i = 0; i < uniformCount; i++)
        {
            string name = GL.GetActiveUniform(Handle, i, out _, out var type);
            if (!type.ToString().Contains("Sampler", StringComparison.Ordinal))
                continue;
            int location = GL.GetUniformLocation(Handle, name);
            GL.GetUniform(Handle, location, out int unit);
            if (unit == 0) atZero.Add((name, location));
            else { _samplers[name] = unit; units.Add(unit); }
        }
        // Samplers left at unit 0 (no layout(binding)): the first keeps 0 if no explicit sampler has it, the rest move to free units.
        int nextUnit = 0;
        foreach (var (name, location) in atZero)
        {
            while (units.Contains(nextUnit)) nextUnit++;
            GL.Uniform1(location, nextUnit);
            _samplers[name] = nextUnit;
            units.Add(nextUnit);
        }
        GL.UseProgram(0);
    }

    private static int Compile(ShaderType type, string source, string name)
    {
        int shader = GL.CreateShader(type);
        GL.ShaderSource(shader, source);
        GL.CompileShader(shader);
        GL.GetShader(shader, ShaderParameter.CompileStatus, out int ok);
        if (ok != 0)
            return shader;
        string log = GL.GetShaderInfoLog(shader);
        GL.DeleteShader(shader);
        throw new InvalidOperationException($"{name}: {type} compile failed: {log}");
    }

    public void Dispose() => GL.DeleteProgram(Handle);
}

/// <summary>
/// SMO's agl shader programs, compiled from the source archives in the user's ShaderData (alLightMap, alDeferredShading,
/// alHdrCompose, …). Archives load on first use; each (program, macros) variation compiles once on the GL thread.
/// </summary>
public sealed class AglShaderLibrary(GameRomFs romFs) : IDisposable
{
    private readonly Dictionary<string, AglShaderArchive?> _archives = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AglGLProgram?> _programs = new(StringComparer.Ordinal);

    /// <summary>Variations that failed to build, with the reason.</summary>
    public Dictionary<string, string> Failures { get; } = new(StringComparer.Ordinal);

    public AglShaderArchive? Archive(string name)
    {
        if (_archives.TryGetValue(name, out var archive))
            return archive;
        try
        {
            var sarc = SarcArchive.Open(Path.Combine(romFs.Root, "ShaderData", name + ".szs"));
            var entry = sarc.Entries.FirstOrDefault(e => e.Name.EndsWith(".sharc", StringComparison.Ordinal));
            archive = entry != null ? AglShaderArchive.Read(entry.Data.Span) : null;
            if (archive == null) Failures[name] = "no .sharc source archive";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Failures[name] = ex.Message;
        }
        return _archives[name] = archive;
    }

    /// <summary>The program variation, compiling it on first request; null if it can't be built (see <see cref="Failures"/>).</summary>
    public AglGLProgram? Get(string archiveName, string programName, IReadOnlyDictionary<string, string>? macros = null)
    {
        string key = $"{archiveName}/{programName}" + (macros is { Count: > 0 }
            ? "?" + string.Join("&", macros.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => $"{m.Key}={m.Value}"))
            : "");
        if (_programs.TryGetValue(key, out var program))
            return program;
        try
        {
            var archive = Archive(archiveName);
            var source = archive?.FindProgram(programName);
            if (archive == null || source == null)
                Failures.TryAdd(key, $"no program {programName} in {archiveName}");
            else
                program = new AglGLProgram(key, archive.BuildStage(source, false, macros), archive.BuildStage(source, true, macros));
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException)
        {
            Failures[key] = ex.Message;
        }
        return _programs[key] = program;
    }

    public void Dispose()
    {
        foreach (var program in _programs.Values)
            program?.Dispose();
        _programs.Clear();
    }
}
