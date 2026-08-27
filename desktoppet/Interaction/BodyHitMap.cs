namespace DesktopPet.Interaction;

public sealed class BodyHitMap
{
    private readonly byte[] bgra;

    public BodyHitMap(int width, int height, byte[] bgra)
    {
        Width = width;
        Height = height;
        this.bgra = bgra;
    }

    public int Width { get; }
    public int Height { get; }

    public BodyRegion GetRegion(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return BodyRegion.None;
        var offset = (y * Width + x) * 4;
        var b = bgra[offset];
        var g = bgra[offset + 1];
        var r = bgra[offset + 2];
        var a = bgra[offset + 3];
        if (a < 16 || (r < 32 && g < 32 && b < 32)) return BodyRegion.None;
        if (r > 210 && g > 210 && b > 210) return BodyRegion.Foot;
        if (r > 200 && b > 200 && g < 100) return BodyRegion.Skirt;
        if (g > 200 && b > 200 && r < 100) return BodyRegion.Leg;
        if (r > 200 && g > 200 && b < 100) return BodyRegion.Hair;
        if (r >= g && r >= b) return BodyRegion.Head;
        if (g >= r && g >= b) return BodyRegion.Face;
        if (b >= r && b >= g) return BodyRegion.Torso;
        return BodyRegion.GenericCharacter;
    }
}
