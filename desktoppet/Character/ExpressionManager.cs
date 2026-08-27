using System.Numerics;
using Vortice.Direct2D1;

namespace DesktopPet.Character;

public sealed class ExpressionManager : IDisposable
{
    private readonly Dictionary<string, ExpressionTexture> textures = new(StringComparer.OrdinalIgnoreCase);
    private const double TransitionSeconds = .14;
    private ExpressionTexture? previous;
    private double transitionStartedAt = double.NegativeInfinity;

    public string CurrentId { get; private set; } = "normal";
    public ExpressionTexture Current => textures.TryGetValue(CurrentId, out var value) ? value : textures["normal"];
    public ExpressionTexture? Previous => previous;

    public void Add(string id, ID2D1Bitmap1 bitmap, AlphaMask mask, Vector2 alignmentOffsetSourcePixels)
        => textures[id] = new(bitmap, mask, alignmentOffsetSourcePixels);

    public bool Set(string id, double elapsedSeconds)
    {
        if (!textures.ContainsKey(id)) return false;
        if (id.Equals(CurrentId, StringComparison.OrdinalIgnoreCase)) return true;
        previous = Current;
        CurrentId = id;
        transitionStartedAt = elapsedSeconds;
        return true;
    }

    public float TransitionProgress(double elapsedSeconds)
    {
        if (previous is null) return 1;
        var t = (float)Math.Clamp((elapsedSeconds - transitionStartedAt) / TransitionSeconds, 0, 1);
        if (t >= 1) previous = null;
        return t * t * (3 - 2 * t);
    }

    public void Dispose()
    {
        foreach (var texture in textures.Values) texture.Bitmap.Dispose();
        textures.Clear();
    }
}

public sealed record ExpressionTexture(ID2D1Bitmap1 Bitmap, AlphaMask Mask, Vector2 AlignmentOffsetSourcePixels);
