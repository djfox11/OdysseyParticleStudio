using System.Numerics;
using OdysseyParticleStudio.Formats;
using OdysseyParticleStudio.Smo.Actors;
using OdysseyParticleStudio.Smo.Graphics;
using OdysseyParticleStudio.Vfx.Shaders;
using Xunit;

namespace OdysseyParticleStudio.Tests;

public class GraphicsMathTests
{
    [Fact]
    public void LatitudeNinetyShinesStraightDown()
    {
        var down = GraphicsValues.DirectionFromLongitudeLatitude(0, MathF.PI / 2);
        Assert.Equal(-1, down.Y, 5);
        var horizon = GraphicsValues.DirectionFromLongitudeLatitude(0, 0);
        Assert.Equal(new Vector3(0, 0, -1), horizon);
    }

    [Fact]
    public void SCurveRunsFromBlackToWhiteAndJoinsAtTheCrossover()
    {
        // Cap Kingdom's DefaultArea values.
        var hdr = new HdrComposeParam(0.6f, 8, default, Toe: 0, Shoulder: 0.9f, BlackPoint: 0, WhitePoint: 8, CrossOver: 0.7f,
            0, 0, 0, 0, 0, 1, 0, default, default);
        Assert.Equal(0, hdr.SCurve(0), 5);
        Assert.Equal(1, hdr.SCurve(8), 4);
        Assert.Equal(hdr.SCurve(0.7f - 1e-5f), hdr.SCurve(0.7f), 4);
        Assert.True(hdr.SCurve(2) > hdr.SCurve(1) && hdr.SCurve(1) > hdr.SCurve(0.5f));
    }
}

public class ColorAndSceneTests
{
    [Fact]
    public void AampNamesAreCrc32()
    {
        Assert.Equal(0xf3a0c832u, Aamp.HashName("enable"));
        Assert.Equal(0x9aeacc13u, Aamp.HashName("level"));
    }

    [Fact]
    public void NeutralColorCorrectionIsIdentity()
    {
        var neutral = new ColorCorrection { Enabled = true };
        Assert.True(neutral.IsIdentity);
        var lut = neutral.BakeLut();
        // Texel (r 7, g 0, b 0) is pure red.
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, lut.AsSpan(7 * 4, 4).ToArray());
    }

    [Fact]
    public void ToyCameraLevelsBrightenPerChannel()
    {
        var grade = new ColorCorrection { Enabled = true, ToyCamera = true, ToyLevel1 = new Vector4(2, 1, 0.5f, 1) };
        var c = grade.Apply(new Vector3(0.25f));
        Assert.Equal(0.5f, c.X, 3);   // 0.25^(1/2)
        Assert.Equal(0.25f, c.Y, 3);
        Assert.Equal(0.0625f, c.Z, 3); // 0.25^2
    }

    [Fact]
    public void SceneBlockHoldsInverseViewAndInverseExposure()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 300), Vector3.Zero, Vector3.UnitY);
        var lighting = new Sim.SceneLighting(0.5f, Vector4.One, -Vector3.UnitY, null, null);
        var d = Sim.GameUniforms.Scene(view, lighting);
        Assert.Equal(2, d[0], 5);
        Assert.Equal(300, d[3 * 4 + 3 + 8], 3); // row 5 (third row of the inverse view), w = camera z
        // Light shining down, seen by a level camera: view-space travel direction is down.
        Assert.Equal(-1, d[2 * 4 + 1], 4);
    }
}

public class GraphicsDataTests
{
    [RomFsFact]
    public void ReadsCapKingdomColorCorrection()
    {
        var graphics = GraphicsLibrary.Load(TestRomFs.RomFs!);
        var cc = graphics.GetColorCorrection(graphics.GetStageAreas("CapWorldHomeStage")[0].PresetName)!;
        Assert.False(cc.IsIdentity);
        Assert.True(cc.ToyCamera);
        var grey = cc.Apply(new Vector3(0.5f));
        Assert.True(grey.Z > grey.X && grey.X > 0.5f, $"a cool lift, got {grey}");
    }

    [RomFsFact]
    public void ReadsPresetsLightMapsAndStageAreas()
    {
        var graphics = GraphicsLibrary.Load(TestRomFs.RomFs!);
        Assert.True(graphics.PresetNames.Count > 300, $"{graphics.PresetNames.Count} presets");
        Assert.True(graphics.LightMapNames.Count > 800, $"{graphics.LightMapNames.Count} light maps");

        var areas = graphics.GetStageAreas("CapWorldHomeStage");
        Assert.Contains(areas, a => a.AreaName == "DefaultArea" && a.Suffix == "");
        var preset = graphics.GetPreset(areas[0].PresetName)!;
        Assert.Equal(8, preset.Hdr.ToneMapType);
        Assert.True(preset.LightColor.X > 1, "the directional light is HDR");

        var obj = preset.Category("Obj")!;
        var map = graphics.GetLightMap(obj.MapName!)!;
        Assert.False(map.IsSphere);
        Assert.NotEmpty(map.Lights);
        var player = preset.Category("Player")!;
        Assert.True(graphics.GetLightMap(player.SphereMapName!)!.IsSphere);
    }

    [RomFsFact]
    public void ReadsActorMaterialCategories()
    {
        var catalog = new CatalogFixture().Catalog;
        Assert.Equal("Obj", ActorLoader.Load(catalog.RomFs, catalog.Database, "Kuribo").Body.MaterialCategory);
        Assert.Equal("Player", ActorLoader.Load(catalog.RomFs, catalog.Database, "Mario").Body.MaterialCategory);
    }

    [RomFsFact]
    public void BuildsAglShaderSourceForEveryProgram()
    {
        foreach (string name in new[] { "alLightMap", "alDeferredShading", "alHdrCompose", "alRenderFog" })
        {
            var sarc = SarcArchive.Open(Path.Combine(TestRomFs.RomFs!.Root, "ShaderData", name + ".szs"));
            var archive = AglShaderArchive.Read(sarc.Entries.First(e => e.Name.EndsWith(".sharc")).Data.Span);
            Assert.NotEmpty(archive.Programs);
            foreach (var program in archive.Programs)
            {
                foreach (bool fragment in new[] { false, true })
                {
                    string text = archive.BuildStage(program, fragment);
                    Assert.StartsWith("#version", text);
                    Assert.DoesNotContain("#include", text);
                    Assert.All(text, c => Assert.True(c <= '~', $"{program.Name}: non-ASCII left in the source"));
                }
            }
        }
    }
}
