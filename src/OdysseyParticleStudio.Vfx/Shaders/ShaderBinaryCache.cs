using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace OdysseyParticleStudio.Vfx.Shaders;

/// <summary>A linked program binary plus what drawing with it needs, so a cached variation needs no translation.</summary>
public sealed record CachedShader(int Format, byte[] Binary, IReadOnlyList<GameShaderInput> Inputs, byte[] VertexConstants, byte[] FragmentConstants);

/// <summary>
/// Linked GL program binaries on disk, under %LOCALAPPDATA%\OdysseyParticleStudio\ShaderCache\&lt;driver&gt;\.
/// Entries are keyed by the BNSH bytecode plus the build of the translation code, so a cached variation is found
/// without translating it; a new driver (different folder) or a translator change (different keys) starts over.
/// Thread-safe: all methods are plain file I/O.
/// </summary>
public sealed class ShaderBinaryCache
{
    private const int Magic = 0x3142504F; // "OPB1"

    /// <summary>Changes whenever the code that turns bytecode into GLSL changes (see <see cref="ShaderTranslator.BuildStamp"/>).</summary>
    private static readonly byte[] TranslationStamp = Encoding.UTF8.GetBytes("ops-shader-1|" + ShaderTranslator.BuildStamp);

    /// <param name="driver">Identifies the GL driver (binaries are only valid for the driver that produced them).</param>
    /// <param name="root">Cache root; defaults to <see cref="Root"/>.</param>
    public ShaderBinaryCache(string driver, string? root = null)
    {
        string driverHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(driver)))[..16];
        Directory = Path.Combine(root ?? Root, driverHash);
        RemoveUnfinishedWrites();
    }

    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdysseyParticleStudio", "ShaderCache");

    /// <summary>The folder for the current driver.</summary>
    public string Directory { get; }

    /// <summary>Cache key of a shader variation (vertex + fragment bytecode), or null if it has no such stages.</summary>
    /// <param name="salt">Distinguishes programs prepared differently from the same bytecode (e.g. "material").</param>
    public static string? KeyOf(ShaderLibrary.BnshFile.ShaderVariation? variation, string salt = "")
    {
        var program = variation?.BinaryProgram;
        byte[]? vs = program?.VertexShader?.ByteCode, fs = program?.FragmentShader?.ByteCode;
        if (vs == null || fs == null)
            return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(TranslationStamp);
        if (salt.Length > 0) // particle programs (no salt) keep their keys
            hash.AppendData(Encoding.UTF8.GetBytes(salt + "|"));
        hash.AppendData(BitConverter.GetBytes(vs.Length));
        hash.AppendData(vs);
        hash.AppendData(fs);
        return Convert.ToHexString(hash.GetHashAndReset())[..32];
    }

    public bool Contains(string key) => File.Exists(PathOf(key));

    /// <summary>Reads a cached shader, or null if absent or unreadable.</summary>
    public CachedShader? TryRead(string key)
    {
        string path = PathOf(key);
        if (!File.Exists(path))
            return null;
        try
        {
            using var file = File.OpenRead(path);
            using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadInt32() != Magic)
                return null;
            int format = reader.ReadInt32();
            var inputs = new GameShaderInput[reader.ReadInt32()];
            for (int i = 0; i < inputs.Length; i++)
                inputs[i] = new GameShaderInput(reader.ReadString(), reader.ReadInt32());
            var vertexConstants = reader.ReadBytes(reader.ReadInt32());
            var fragmentConstants = reader.ReadBytes(reader.ReadInt32());
            var binary = new byte[reader.ReadInt32()];
            using (var brotli = new BrotliStream(file, CompressionMode.Decompress))
                brotli.ReadExactly(binary);
            return new CachedShader(format, binary, inputs, vertexConstants, fragmentConstants);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Writes an entry atomically (temp file, then rename). Failures are reported and ignored: the cache is optional.</summary>
    public void Write(string key, CachedShader shader)
    {
        string path = PathOf(key), temp = $"{path}.{Guid.NewGuid():N}.tmp";
        if (File.Exists(path))
            return; // same key, same content (e.g. a requested compile and the warm-up finished the same program)
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            using (var file = File.Create(temp))
            {
                using (var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(Magic);
                    writer.Write(shader.Format);
                    writer.Write(shader.Inputs.Count);
                    foreach (var input in shader.Inputs)
                    {
                        writer.Write(input.Name);
                        writer.Write(input.Location);
                    }
                    writer.Write(shader.VertexConstants.Length);
                    writer.Write(shader.VertexConstants);
                    writer.Write(shader.FragmentConstants.Length);
                    writer.Write(shader.FragmentConstants);
                    writer.Write(shader.Binary.Length);
                }
                using var brotli = new BrotliStream(file, CompressionLevel.Fastest);
                brotli.Write(shader.Binary);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Losing a race with another writer of the same key leaves an equivalent file in place: not an error.
            if (!File.Exists(path))
                Console.Error.WriteLine($"Could not cache shader binary: {ex.Message}");
            TryDelete(temp);
        }
    }

    /// <summary>Removes one entry (e.g. a binary the driver rejected).</summary>
    public void Remove(string key) => TryDelete(PathOf(key));

    /// <summary>Temp files left by a process that exited mid-write (this cache's own "*.tmp" files only).</summary>
    private void RemoveUnfinishedWrites()
    {
        try
        {
            if (System.IO.Directory.Exists(Directory))
                foreach (string temp in System.IO.Directory.EnumerateFiles(Directory, "*.tmp*"))
                    TryDelete(temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string PathOf(string key) => Path.Combine(Directory, key + ".bin");
}
