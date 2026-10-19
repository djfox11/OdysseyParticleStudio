using OpenTK.Graphics.OpenGL;

namespace OdysseyParticleStudio.Rendering;

/// <summary>A linked vertex + fragment GLSL program with cached uniform locations.</summary>
public sealed class GLProgram : IDisposable
{
    private readonly Dictionary<string, int> _uniforms = new(StringComparer.Ordinal);

    public int Handle { get; }

    public GLProgram(string vertexSource, string fragmentSource)
    {
        int vs = Compile(ShaderType.VertexShader, vertexSource);
        int fs = Compile(ShaderType.FragmentShader, fragmentSource);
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
            throw new InvalidOperationException($"Shader link failed: {GL.GetProgramInfoLog(Handle)}");
    }

    public void Use() => GL.UseProgram(Handle);

    public int Uniform(string name)
    {
        if (!_uniforms.TryGetValue(name, out int location))
            _uniforms[name] = location = GL.GetUniformLocation(Handle, name);
        return location;
    }

    public unsafe void SetMatrix(string name, System.Numerics.Matrix4x4 m) =>
        // System.Numerics is row-major with row vectors; GL reads it as the column-major transpose, which is what `M * v` needs.
        GL.UniformMatrix4(Uniform(name), 1, false, &m.M11);

    public void Set(string name, System.Numerics.Vector3 v) => GL.Uniform3(Uniform(name), v.X, v.Y, v.Z);
    public void Set(string name, System.Numerics.Vector4 v) => GL.Uniform4(Uniform(name), v.X, v.Y, v.Z, v.W);
    public void Set(string name, float v) => GL.Uniform1(Uniform(name), v);
    public void Set(string name, int v) => GL.Uniform1(Uniform(name), v);

    private static int Compile(ShaderType type, string source)
    {
        int shader = GL.CreateShader(type);
        GL.ShaderSource(shader, source);
        GL.CompileShader(shader);
        GL.GetShader(shader, ShaderParameter.CompileStatus, out int ok);
        if (ok == 0)
        {
            string log = GL.GetShaderInfoLog(shader);
            GL.DeleteShader(shader);
            throw new InvalidOperationException($"{type} compile failed: {log}");
        }
        return shader;
    }

    public void Dispose() => GL.DeleteProgram(Handle);
}
