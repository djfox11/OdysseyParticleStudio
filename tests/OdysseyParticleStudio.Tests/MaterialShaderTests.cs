using System.Numerics;
using System.Text.RegularExpressions;
using BfresLibrary;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Smo.Actors;
using OdysseyParticleStudio.Vfx.Shaders;
using Xunit;
using Xunit.Abstractions;

namespace OdysseyParticleStudio.Tests;

public class MaterialUniformTests
{
    [Fact]
    public void EnvViewStoresRowsOfColumnVectorMatrices()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 50, 200), Vector3.Zero, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 1, 1000);
        var bytes = MaterialUniforms.EnvView(view, projection);
        float F(int row, int column) => BitConverter.ToSingle(bytes, row * 16 + column * 4);

        Assert.Equal(4800, bytes.Length);
        // Row 0 is the first row of the column-vector view matrix: (M11, M21, M31, M41).
        Assert.Equal(view.M11, F(0, 0));
        Assert.Equal(view.M41, F(0, 3));
        // Rows 6–9: projection·view; row 9 is the w row.
        var viewProjection = view * projection;
        Assert.Equal(viewProjection.M14, F(9, 0));
        // Row 20: cInvExposure, uIrradianceScale (floats; CSS writes an int 1 here); row 21: light in view space, fetch U 1.
        Assert.Equal(1f, F(20, 0));
        Assert.Equal(1f, F(20, 1));
        Assert.Equal(MaterialUniforms.CssLightDirection.X, F(21, 0));
        Assert.Equal(1f, F(21, 3));
    }

    [Fact]
    public void EnvViewPutsTheGameLightInViewSpaceWithDepthRange()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(200, 0, 0), Vector3.Zero, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 10, 1000);
        var bytes = MaterialUniforms.EnvView(view, projection, Vector3.UnitY, 10, 1000, new Vector2(640, 360));
        float F(int row, int column) => BitConverter.ToSingle(bytes, row * 16 + column * 4);

        // World up seen from the side is view-space up.
        Assert.Equal(1, F(21, 1), 5);
        Assert.Equal(new[] { 10f, 1000f, 990f, 1 / 990f }, new[] { F(22, 0), F(22, 1), F(22, 2), F(22, 3) });
        Assert.Equal(640, F(24, 0));
        Assert.Equal(200, F(25, 0), 3);
    }

    [Fact]
    public void PaletteUsesInverseBindForSmoothMatricesOnly()
    {
        var bind = Matrix4x4.CreateTranslation(0, 10, 0);
        Matrix4x4.Invert(bind, out var inverse);
        var world = Matrix4x4.CreateTranslation(5, 10, 0);
        // Palette: matrix 0 is smooth for bone 0, matrix 1 is rigid for bone 0.
        var palette = MaterialUniforms.SkeletonPalette([0, 0], smoothCount: 1, [world], [inverse], Matrix4x4.Identity);
        Assert.Equal(5, palette[3]);   // smooth: inverse bind · world translates by (5, 0, 0)
        Assert.Equal(0, palette[7]);
        Assert.Equal(5, palette[12 + 3]);  // rigid: world translates by (5, 10, 0)
        Assert.Equal(10, palette[12 + 7]);
    }

    [Fact]
    public void ShapeBlockHoldsBoneRowsAndSkinCount()
    {
        var data = MaterialUniforms.Shape(Matrix4x4.CreateTranslation(1, 2, 3), skinCount: 2);
        Assert.Equal([1f, 2f, 3f], new[] { data[3], data[7], data[11] });
        Assert.Equal(2, BitConverter.SingleToInt32Bits(data[12]));
    }

    [Fact]
    public void IdentityTextureSrtIsIdentityInEveryMode()
    {
        foreach (var mode in new[] { TexSrtMode.ModeMaya, TexSrtMode.Mode3dsMax, TexSrtMode.ModeSoftimage })
        {
            var srt = new TexSrt { Mode = mode, Scaling = new Syroot.Maths.Vector2F(1, 1), Rotation = 0, Translation = new Syroot.Maths.Vector2F(0, 0) };
            var m = MaterialUniforms.TexSrt2x3(srt);
            Assert.Equal(1, m[0], 5);
            Assert.Equal(1, m[3], 5);
            Assert.Equal(0, m[1], 5);
            Assert.Equal(0, m[2], 5);
        }
    }
}

public class MaterialShaderTests(CatalogFixture fixture, ITestOutputHelper output) : IClassFixture<CatalogFixture>
{
    private static readonly Regex Block = new(@"layout \(binding = (\d+), std140\) uniform _(\w+)");
    private static readonly Regex Sampler = new(@"layout \(binding = (\d+)\) uniform \w+ (\w+);");

    private EffectCatalog Catalog => fixture.Catalog ?? throw new InvalidOperationException("No romfs");

    [RomFsFact]
    public void MarioAndKuriboMaterialsResolveToFullyBoundPrograms()
    {
        var archive = MaterialShaderArchive.Load(Catalog.RomFs);
        int programs = 0;
        foreach (string name in new[] { "Kuribo", "Mario" })
        {
            var actor = ActorLoader.Load(Catalog.RomFs, Catalog.Database, name);
            foreach (var model in new[] { actor.Body.Model }.Concat(actor.Parts.Select(p => p.Model.Model)))
            {
                foreach (var mesh in model.Meshes)
                {
                    var material = model.Source!.Materials[mesh.Source!.MaterialIndex];
                    var program = archive.Find(material, mesh.Source.VertexSkinCount);
                    Assert.True(program != null, $"{model.Name}/{material.Name} has no program");
                    var source = MaterialShaderSource.Create(ShaderTranslator.Translate(program!.Model.GetVariation(program.Index), program.Index, compute: false));
                    programs++;

                    // Every block and sampler the program declares has a known binding.
                    foreach (Match m in Block.Matches(source.Vertex + source.Fragment))
                        Assert.True(int.Parse(m.Groups[1].Value) != MaterialShaderBindings.Unknown, $"{material.Name}: unmapped block {m.Groups[2].Value}");
                    foreach (Match m in Sampler.Matches(source.Vertex + source.Fragment))
                        Assert.True(int.Parse(m.Groups[1].Value) < MaterialShaderBindings.Unknown2D, $"{material.Name}: unmapped sampler {m.Groups[2].Value}");
                    // The G-buffer outputs stay where the game writes them: light buffer at 0 (what a single target keeps).
                    Assert.Contains("layout (location = 0) out vec4 oLightBuf;", source.Fragment);
                    Assert.Contains(source.Inputs, i => i.Name == "aPosition" && i.Location == 0);
                }
            }
        }
        output.WriteLine($"{programs} material programs checked");
    }
}
