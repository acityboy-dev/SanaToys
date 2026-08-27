namespace DesktopPet.Character;

public sealed class AlphaMask
{
    private readonly byte[] alpha;

    public AlphaMask(int width, int height, byte[] alpha)
    {
        Width = width;
        Height = height;
        this.alpha = alpha;
    }

    public int Width { get; }
    public int Height { get; }

    public bool Hit(int x, int y, byte threshold)
        => (uint)x < (uint)Width && (uint)y < (uint)Height && alpha[y * Width + x] >= threshold;
}
