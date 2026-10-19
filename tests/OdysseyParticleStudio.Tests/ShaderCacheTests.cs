using OdysseyParticleStudio.Vfx.Shaders;
using Xunit;

namespace OdysseyParticleStudio.Tests;

public sealed class ShaderBinaryCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ops-shadercache-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void RoundTripsBinaryAndDrawInterface()
    {
        var cache = new ShaderBinaryCache("vendor|renderer|4.6", _root);
        var binary = Enumerable.Range(0, 5000).Select(i => (byte)(i % 7)).ToArray();
        var shader = new CachedShader(0x8E21, binary, [new GameShaderInput("sysLocalPosAttr", 0), new GameShaderInput("sysScaleAttr", 3)], [1, 2, 3], [4, 5]);

        Assert.False(cache.Contains("ABC"));
        Assert.Null(cache.TryRead("ABC"));
        cache.Write("ABC", shader);

        Assert.True(cache.Contains("ABC"));
        var read = cache.TryRead("ABC");
        Assert.NotNull(read);
        Assert.Equal(shader.Format, read.Format);
        Assert.Equal(binary, read.Binary);
        Assert.Equal(shader.Inputs, read.Inputs);
        Assert.Equal(shader.VertexConstants, read.VertexConstants);
        Assert.Equal(shader.FragmentConstants, read.FragmentConstants);

        cache.Remove("ABC");
        Assert.False(cache.Contains("ABC"));
    }

    [Fact]
    public void SeparatesDriversAndClearsUnfinishedWrites()
    {
        var a = new ShaderBinaryCache("driver A", _root);
        var b = new ShaderBinaryCache("driver B", _root);
        Assert.NotEqual(a.Directory, b.Directory);

        Directory.CreateDirectory(a.Directory);
        string leftover = Path.Combine(a.Directory, "KEY.bin.0123.tmp");
        File.WriteAllBytes(leftover, [1, 2, 3]);
        _ = new ShaderBinaryCache("driver A", _root);
        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public void IgnoresCorruptEntries()
    {
        var cache = new ShaderBinaryCache("driver", _root);
        Directory.CreateDirectory(cache.Directory);
        File.WriteAllBytes(Path.Combine(cache.Directory, "BAD.bin"), [1, 2, 3, 4, 5]);
        Assert.Null(cache.TryRead("BAD"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
