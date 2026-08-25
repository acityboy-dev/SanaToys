namespace US88.Core.Capture;

/// <summary>
/// A rectangle in DESKTOP coordinates (the virtual screen), which is what the app
/// stores in settings and what the region-select overlay produces. Desktop
/// coordinates can be negative: secondary monitors sit left of or above the
/// primary one, as they do on this machine.
/// </summary>
public readonly record struct CaptureRegion(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public double AspectRatio => Height == 0 ? 0 : (double)Width / Height;

    /// <summary>Convert to coordinates relative to the given monitor's origin.</summary>
    public CaptureRegion ToMonitorLocal(MonitorInfo monitor) =>
        new(X - monitor.X, Y - monitor.Y, Width, Height);

    /// <summary>Clamp to a monitor-local area of the given size.</summary>
    public CaptureRegion ClampTo(int width, int height)
    {
        int x = Math.Clamp(X, 0, Math.Max(0, width - 1));
        int y = Math.Clamp(Y, 0, Math.Max(0, height - 1));
        int w = Math.Clamp(Width, 1, Math.Max(1, width - x));
        int h = Math.Clamp(Height, 1, Math.Max(1, height - y));
        return new CaptureRegion(x, y, w, h);
    }

    /// <summary>
    /// The largest sub-rectangle of this region with the given aspect ratio,
    /// centred. Used when the user wants no distortion.
    /// </summary>
    public CaptureRegion CenterCropToAspect(double aspect)
    {
        if (IsEmpty || aspect <= 0) return this;
        int w = Width, h = (int)Math.Round(Width / aspect);
        if (h > Height)
        {
            h = Height;
            w = (int)Math.Round(Height * aspect);
        }
        return new CaptureRegion(X + (Width - w) / 2, Y + (Height - h) / 2, w, h);
    }

    public override string ToString() => $"{Width}x{Height}+{X}+{Y}";

    /// <summary>Parse "WxH+X+Y", the form used in logs and the settings file.</summary>
    public static bool TryParse(string? text, out CaptureRegion region)
    {
        region = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = System.Text.RegularExpressions.Regex.Match(
            text.Trim(), @"^(-?\d+)\s*[xX]\s*(-?\d+)\s*\+\s*(-?\d+)\s*\+\s*(-?\d+)$");
        if (!m.Success) return false;
        region = new CaptureRegion(int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value),
                                   int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        return true;
    }
}
