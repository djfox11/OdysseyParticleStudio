using OdysseyParticleStudio.Vfx.Textures;
using Syroot.NintenTools.NSW.Bntx;
using Syroot.NintenTools.NSW.Bntx.GFX;

namespace OdysseyParticleStudio.Vfx;

/// <summary>
/// A BNTX texture: either an effect texture (referenced through the ptcl descriptor table, GTNT) or a model texture
/// (<see cref="Resource"/> is null).
/// </summary>
public sealed class TextureEntry
{
    /// <summary>The effect file the texture belongs to; null for model textures.</summary>
    public PtclResource? Resource { get; }
    public int Index { get; }
    public ulong Id { get; }
    public Texture Texture { get; }
    public TextureFormatInfo Format { get; }

    public string Name => Texture.Name;
    public int Width => (int)Texture.Width;
    public int Height => (int)Texture.Height;
    public int MipCount => Math.Max(1, (int)Texture.MipCount);
    public int LayerCount => Math.Max(1, (int)Texture.ArrayLength);
    public bool IsCubemap => Texture.SurfaceDim.ToString().Contains("Cube", StringComparison.OrdinalIgnoreCase);

    public TextureChannel[] ChannelMapping => [
        MapChannel(Texture.ChannelRed), MapChannel(Texture.ChannelGreen),
        MapChannel(Texture.ChannelBlue), MapChannel(Texture.ChannelAlpha)];

    /// <summary>A texture that doesn't belong to an effect file (e.g. from a model's BNTX).</summary>
    public static TextureEntry FromBntx(Texture texture, int index = 0) => new(null, index, 0, texture);

    internal TextureEntry(PtclResource? resource, int index, ulong id, Texture texture)
    {
        Resource = resource;
        Index = index;
        Id = id;
        Texture = texture;
        Format = TextureFormatInfo.FromBntxName(texture.Format.ToString());
    }

    private static TextureChannel MapChannel(ChannelType type) => type.ToString() switch
    {
        "Zero" => TextureChannel.Zero,
        "One" => TextureChannel.One,
        "Red" => TextureChannel.Red,
        "Green" => TextureChannel.Green,
        "Blue" => TextureChannel.Blue,
        "Alpha" => TextureChannel.Alpha,
        _ => TextureChannel.Zero,
    };

    public override string ToString() => Name;
}
