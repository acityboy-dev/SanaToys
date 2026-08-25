namespace US88.Core.Led;

/// <summary>
/// What the ring shows.
///
/// The vendor software offers nineteen named effects, but none of them are firmware
/// features: the host computes every frame and streams it at about 30 fps. So there
/// is nothing to reverse-engineer per effect -- we compute whatever we want. This is
/// a deliberately small set plus the one thing the vendor cannot do, which is follow
/// the screen we are already capturing.
/// </summary>
public enum LedMode
{
    /// <summary>Ring dark. Sent as black, since there is no off command.</summary>
    Off,
    /// <summary>One fixed colour.</summary>
    Static,
    /// <summary>Hue sweep, the whole ring one colour at a time.</summary>
    Rainbow,
    /// <summary>Hue spread around the ring, rotating.</summary>
    RainbowWave,
    /// <summary>One colour fading in and out.</summary>
    Breathing,
    /// <summary>Colours taken from the edges of the captured screen region.</summary>
    Ambient,

    /// <summary>
    /// Alignment aid, not an effect.
    ///
    /// Ambient mode needs to know where the ring physically starts and which way its
    /// indices run, and neither is documented. This paints each SAMPLED EDGE a different
    /// colour, so the mapping can be read off the hardware instead of guessed:
    ///
    ///   RED     the samples taken from the panel image's TOP edge      (6 LEDs)
    ///   GREEN   ... RIGHT edge                                        (24 LEDs)
    ///   BLUE    ... BOTTOM edge                                        (6 LEDs)
    ///   YELLOW  ... LEFT edge                                         (24 LEDs)
    ///   WHITE   a single dot at sample 0, the top-left corner
    ///
    /// Whichever physical edge shows green is the one our "right edge" samples are
    /// reaching. Report where each colour landed and the offset and direction follow
    /// directly -- no nudging required.
    ///
    /// The edge sizes come from the panel geometry: a 480x1920 perimeter is 4800 px, so
    /// 60 LEDs land every 80 px, giving 6 / 24 / 6 / 24.
    /// </summary>
    Align,
}

/// <summary>
/// A 60-colour snapshot sampled from the screen, handed from the capture loop to the
/// LED loop.
///
/// The two run on different threads at different rates: the capture loop only
/// produces samples when it composes a frame, while the ring keeps animating even on
/// a static screen. A lock around a small array is far simpler than a queue here,
/// and there is never contention worth measuring -- one writer, one reader, 60
/// entries.
/// </summary>
public sealed class AmbientBuffer
{
    private readonly LedColor[] _colors = new LedColor[LedRing.LedCount];
    private readonly object _gate = new();
    public bool HasData { get; private set; }

    public void Publish(ReadOnlySpan<LedColor> colors)
    {
        lock (_gate)
        {
            int n = Math.Min(colors.Length, _colors.Length);
            for (int i = 0; i < n; i++) _colors[i] = colors[i];
            HasData = n > 0;
        }
    }

    public void CopyTo(Span<LedColor> destination)
    {
        lock (_gate)
        {
            int n = Math.Min(destination.Length, _colors.Length);
            for (int i = 0; i < n; i++) destination[i] = _colors[i];
        }
    }
}

/// <summary>Settings the effect engine needs. Plain data, copied per frame.</summary>
public sealed record LedSettings
{
    public LedMode Mode { get; init; } = LedMode.Off;
    public LedColor Color { get; init; } = new(0, 120, 255);

    /// <summary>Overall brightness, 0..100.</summary>
    public int Brightness { get; init; } = 100;

    /// <summary>Animation speed, 1..10. 5 is a comfortable default.</summary>
    public int Speed { get; init; } = 5;

    /// <summary>
    /// Rotate the mapping around the ring. The physical order of the LEDs relative to
    /// the panel is not documented anywhere we could find, so ambient mode is aligned
    /// by eye with this and <see cref="Reverse"/>.
    /// </summary>
    public int Offset { get; init; }

    /// <summary>Walk the ring the other way.</summary>
    public bool Reverse { get; init; }
}

/// <summary>
/// Computes one ring frame. Stateless apart from the clock passed in, so the same
/// engine can serve a preview and the device without them drifting apart.
/// </summary>
public static class LedEffects
{
    /// <summary>
    /// Fill <paramref name="output"/> for the given moment.
    /// </summary>
    /// <param name="elapsedSeconds">Seconds since the effect started.</param>
    public static void Render(LedSettings settings, double elapsedSeconds,
                              AmbientBuffer? ambient, Span<LedColor> output)
    {
        int count = output.Length;
        double brightness = Math.Clamp(settings.Brightness, 0, 100) / 100.0;
        // Speed 1..10 maps to a gentle 0.05 Hz through a lively 0.5 Hz.
        double rate = Math.Clamp(settings.Speed, 1, 10) * 0.05;

        switch (settings.Mode)
        {
            case LedMode.Off:
                output.Fill(LedColor.Black);
                return;

            case LedMode.Static:
                output.Fill(settings.Color.Scale(brightness));
                break;

            case LedMode.Rainbow:
            {
                double hue = elapsedSeconds * rate * 360.0;
                var c = LedColor.FromHsv(hue, 1.0, brightness);
                output.Fill(c);
                break;
            }

            case LedMode.RainbowWave:
            {
                double baseHue = elapsedSeconds * rate * 360.0;
                for (int i = 0; i < count; i++)
                    output[i] = LedColor.FromHsv(baseHue + i * 360.0 / count, 1.0, brightness);
                break;
            }

            case LedMode.Breathing:
            {
                // Sine in 0..1, never fully dark so the ring does not look broken.
                double phase = (Math.Sin(elapsedSeconds * rate * 2 * Math.PI) + 1) / 2;
                double level = 0.08 + 0.92 * phase;
                output.Fill(settings.Color.Scale(brightness * level));
                break;
            }

            case LedMode.Ambient:
            {
                if (ambient is null || !ambient.HasData)
                {
                    output.Fill(settings.Color.Scale(brightness * 0.3));
                    break;
                }
                ambient.CopyTo(output);
                for (int i = 0; i < count; i++) output[i] = output[i].Scale(brightness);
                break;
            }

            case LedMode.Align:
            {
                // Edge lengths in LEDs, from the panel perimeter: top, right, bottom, left.
                int w = Us88Protocol.PanelWidth, h = Us88Protocol.PanelHeight;
                double perimeter = 2.0 * (w + h);
                int topEnd = (int)Math.Round(count * w / perimeter);
                int rightEnd = topEnd + (int)Math.Round(count * h / perimeter);
                int bottomEnd = rightEnd + (int)Math.Round(count * w / perimeter);

                for (int i = 0; i < count; i++)
                {
                    var c = i < topEnd ? new LedColor(255, 0, 0)        // top    red
                          : i < rightEnd ? new LedColor(0, 255, 0)      // right  green
                          : i < bottomEnd ? new LedColor(0, 80, 255)    // bottom blue
                          : new LedColor(255, 200, 0);                  // left   yellow
                    output[i] = c.Scale(brightness);
                }
                // Mark sample 0, the image's top-left corner.
                if (count > 0) output[0] = new LedColor(255, 255, 255).Scale(brightness);
                break;
            }
        }

        ApplyMapping(settings, output);
    }

    /// <summary>
    /// Rotate and/or reverse the ring order in place, so ambient mode can be lined up
    /// with the physical LED layout without knowing it in advance.
    /// </summary>
    private static void ApplyMapping(LedSettings settings, Span<LedColor> output)
    {
        int count = output.Length;
        if (count == 0) return;
        int offset = ((settings.Offset % count) + count) % count;
        if (offset == 0 && !settings.Reverse) return;

        Span<LedColor> temp = stackalloc LedColor[count];
        output.CopyTo(temp);
        for (int i = 0; i < count; i++)
        {
            int src = settings.Reverse ? count - 1 - i : i;
            output[(i + offset) % count] = temp[src];
        }
    }

    /// <summary>
    /// Sample a captured BGRA frame's border into ring colours.
    ///
    /// The samples walk the perimeter clockwise from the top-left, averaging a band
    /// just inside the edge. A band rather than a single pixel because one pixel of a
    /// desktop is often pure black or pure white and makes the ring flicker.
    ///
    /// Call this with the PANEL's dimensions and the composed frame, not with the raw
    /// capture. On a 480x1920 panel the perimeter is 4800 px and 60 LEDs land every
    /// 80 px, which distributes them 6 / 24 / 6 / 24 across top / right / bottom /
    /// left -- the proportions the ring physically has. Feeding a source region of a
    /// different aspect would put the wrong number of LEDs on each edge.
    /// </summary>
    public static void SampleBorder(ReadOnlySpan<byte> bgra, int width, int height,
                                    int stride, Span<LedColor> output)
    {
        int count = output.Length;
        if (count == 0 || width <= 0 || height <= 0) return;

        // Band depth: a twentieth of the shorter side, at least 2px, at most 24.
        int depth = Math.Clamp(Math.Min(width, height) / 20, 2, 24);
        double perimeter = 2.0 * (width + height);

        for (int i = 0; i < count; i++)
        {
            double along = perimeter * i / count;
            long r = 0, g = 0, b = 0;
            int n = 0;

            // Walk the four sides in order: top, right, bottom, left.
            for (int d = 0; d < depth; d++)
            {
                int x, y;
                if (along < width) { x = (int)along; y = d; }
                else if (along < width + height) { x = width - 1 - d; y = (int)(along - width); }
                else if (along < 2 * width + height)
                {
                    x = width - 1 - (int)(along - width - height);
                    y = height - 1 - d;
                }
                else { x = d; y = height - 1 - (int)(along - 2 * width - height); }

                if ((uint)x >= (uint)width || (uint)y >= (uint)height) continue;
                int at = y * stride + x * 4;
                if (at + 2 >= bgra.Length) continue;
                b += bgra[at];
                g += bgra[at + 1];
                r += bgra[at + 2];
                n++;
            }

            output[i] = n == 0
                ? LedColor.Black
                : new LedColor((byte)(r / n), (byte)(g / n), (byte)(b / n));
        }
    }
}
