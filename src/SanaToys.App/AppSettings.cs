using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using US88.Core;
using US88.Core.Capture;
using US88.Core.Led;

namespace US88Control.App;

/// <summary>
/// Persisted configuration. Written to
/// %APPDATA%\US88Control\settings.json so it survives reinstalls of the app
/// itself, and kept deliberately flat so it can be hand-edited.
/// </summary>
public sealed class AppSettings
{
    /// <summary>GDI device name, e.g. "\\.\DISPLAY21". Empty means "pick a default".</summary>
    public string MonitorDeviceName { get; set; } = "";

    /// <summary>Capture region in DESKTOP coordinates, as "WxH+X+Y".</summary>
    public string Region { get; set; } = "";

    public int Fps { get; set; } = 15;
    /// <summary>Backlight level, 0..50. 50 is the panel's hardware maximum.</summary>
    public int Brightness { get; set; } = Us88Protocol.MaxBrightness;
    public int JpegQuality { get; set; } = JpegFrame.DefaultQuality;
    /// <summary>
    /// Orientation of the MIRRORED IMAGE on the panel. This follows the shape of the
    /// capture region: a landscape region needs a quarter turn, a region already shaped
    /// like the panel needs none.
    /// </summary>
    public PanelRotation Rotation { get; set; } = PanelRotation.None;

    /// <summary>
    /// How the panel is physically MOUNTED, which is what the firmware's offline clock
    /// follows. Sent as the 0x0D rotate parameter.
    ///
    /// Separate from <see cref="Rotation"/> because they answer different questions:
    /// this one does not change when the capture region does, and it is all the panel
    /// has to go on once the host is off. Null means "not set yet" and inherits
    /// Rotation, so settings files written before the split keep behaving as they did.
    /// </summary>
    public PanelRotation? ClockRotation { get; set; }

    /// <summary>Mounting orientation, resolved. Always set after <see cref="Load"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PanelRotation EffectiveClockRotation => ClockRotation ?? Rotation;

    /// <summary>
    /// Rotation applied to the PREVIEW THUMBNAIL only. Nothing about the capture or the
    /// transmitted frame changes.
    ///
    /// The panel can be mounted at any angle, and the preview is only useful if it sits
    /// the same way up as the hardware in front of the user. That is a property of where
    /// the panel is bolted, not of the signal, so it is kept apart from
    /// <see cref="Rotation"/> and <see cref="ClockRotation"/>, both of which the device
    /// actually acts on.
    /// </summary>
    public PanelRotation PreviewRotation { get; set; } = PanelRotation.None;

    /// <summary>
    /// Capture backend. Auto prefers Desktop Duplication and falls back to GDI when an
    /// output refuses it, which is a normal condition on some virtual display drivers
    /// rather than an error worth stopping for.
    /// </summary>
    public CaptureBackend Backend { get; set; } = CaptureBackend.Auto;
    public ScalingMode Scaling { get; set; } = ScalingMode.Fill;

    /// <summary>
    /// Firmware clock shown when no host is driving the panel. Sent as the mode
    /// byte of SyncClock; see docs/US88_PROTOCOL.md 2.10.
    /// </summary>
    public bool OfflineClock { get; set; } = true;

    /// <summary>
    /// Draw the mouse cursor into the mirrored frame. Off by default: no capture
    /// API includes the cursor, so this is extra drawing work that only some uses
    /// want.
    /// </summary>
    public bool ShowCursor { get; set; }

    /// <summary>Start mirroring as soon as the app launches.</summary>
    public bool AutoStartMirroring { get; set; } = true;

    /// <summary>
    /// Start hidden in the notification area, for use with the Windows startup entry.
    /// </summary>
    public bool StartMinimised { get; set; }

    // ------------------------------------------------------------- LED ring
    //
    // The ring is a separate USB device, so its settings sit apart from the panel's.

    public LedMode LedMode { get; set; } = LedMode.Off;

    /// <summary>Static/breathing colour, stored as "R,G,B" so the file stays readable.</summary>
    public string LedColor { get; set; } = "0,120,255";

    public int LedBrightness { get; set; } = 100;
    public int LedSpeed { get; set; } = 5;

    /// <summary>Rotate the ring mapping; used to line ambient mode up by eye.</summary>
    public int LedOffset { get; set; }
    public bool LedReverse { get; set; }

    /// <summary>Build the effect-engine settings from the persisted values.</summary>
    public LedSettings ToLedSettings() => new()
    {
        Mode = LedMode,
        Color = ParseColor(LedColor),
        Brightness = Math.Clamp(LedBrightness, 0, 100),
        Speed = Math.Clamp(LedSpeed, 1, 10),
        Offset = LedOffset,
        Reverse = LedReverse,
    };

    /// <summary>True when the text parses as "R,G,B" with all components 0-255.</summary>
    public static bool IsValidColor(string? text)
    {
        var parts = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        return parts.Length == 3 && parts.All(p => byte.TryParse(p, out _));
    }

    private static US88.Core.Led.LedColor ParseColor(string text)
    {
        var parts = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 3 &&
            byte.TryParse(parts[0], out byte r) &&
            byte.TryParse(parts[1], out byte g) &&
            byte.TryParse(parts[2], out byte b))
            return new US88.Core.Led.LedColor(r, g, b);
        return new US88.Core.Led.LedColor(0, 120, 255);
    }

    /// <summary>
    /// Closing the window hides it to the notification area instead of exiting.
    /// On by default: the app's job is to keep driving the panel, and the window is
    /// only how you configure it.
    /// </summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>Show a SanaToys notification when hiding to the tray.</summary>
    public bool NotifyWhenHidden { get; set; } = true;

    /// <summary>Enable the independently hosted DeepL selection companion.</summary>
    public bool DeepLCompanionEnabled { get; set; } = true;
    /// <summary>Redirect hardware media volume keys to OpenRGB brightness.</summary>
    public bool OpenRgbKnobEnabled { get; set; }

    /// <summary>Brightness percentage changed by one knob step.</summary>
    public int OpenRgbKnobStepPercent { get; set; } = 5;

    /// <summary>
    /// Slow down to <see cref="IdleIntervalMs"/> when consecutive frames are
    /// identical. The vendor software itself falls back to about 1 Hz on a static
    /// screen, so this stays inside observed behaviour while cutting USB traffic and
    /// CPU.
    /// </summary>
    public bool ThrottleWhenStatic { get; set; } = true;

    /// <summary>
    /// Keep the last N frames that were sent, as files, for diagnosing corruption.
    /// Zero, the default, does nothing at all.
    ///
    /// This exists because "part of the frame came out wrong" cannot be diagnosed from
    /// the panel: the same symptom is produced by a bad capture, a bad encode and a bad
    /// transfer, and they need different fixes. Decoding the exact bytes that went on
    /// the wire separates them -- if the dumped JPEG is corrupt, the fault is before the
    /// USB write; if it decodes cleanly, it is on the wire or in the panel.
    ///
    /// Files go to a "dump" folder next to this settings file and are overwritten in a
    /// ring, so the cost is bounded no matter how long it is left on.
    /// </summary>
    public int DumpFrames { get; set; }

    /// <summary>
    /// Refresh interval while the screen is static, in milliseconds. Named after the
    /// reference implementation's "update interval", which uses the same 100-10000
    /// range with a 1000 ms default -- an interval is easier to reason about than a
    /// fractional frame rate.
    /// </summary>
    public int IdleIntervalMs { get; set; } = 1000;

    /// <summary>
    /// Bilinear sampling when scaling. The reference GUI calls this "smooth edges".
    /// Off by default: it costs four taps per pixel instead of one.
    /// </summary>
    public bool SmoothScaling { get; set; }

    // ------------------------------------------------------------------ storage

    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "US88Control");

    public static string FilePath => Path.Combine(Dir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(
                    File.ReadAllText(FilePath), JsonOptions);
                if (loaded is not null) return loaded.Normalised();
            }
        }
        catch (Exception)
        {
            // A corrupt or partially written settings file must never stop the app
            // from starting; defaults are always usable.
        }
        return new AppSettings().Normalised();
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        // Write to a temp file and move it into place, so an interrupted save cannot
        // leave a truncated settings file behind.
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(tmp, FilePath, overwrite: true);
    }

    private AppSettings Normalised()
    {
        Fps = Us88Panel.ClampFrameRate(Fps);
        IdleIntervalMs = Math.Clamp(IdleIntervalMs, 100, 10_000);
        LedBrightness = Math.Clamp(LedBrightness, 0, 100);
        LedSpeed = Math.Clamp(LedSpeed, 1, 10);
        LedOffset = ((LedOffset % 60) + 60) % 60;
        OpenRgbKnobStepPercent = Math.Clamp(OpenRgbKnobStepPercent, 1, 25);
        Brightness = Us88Panel.ClampBrightness(Brightness);
        JpegQuality = Math.Clamp(JpegQuality, 30, 100);
        // Settings written before image and clock rotation were separated carry only
        // Rotation; inheriting it here keeps those files behaving exactly as before.
        ClockRotation ??= Rotation;
        return this;
    }

    /// <summary>
    /// Resolve the configured monitor, falling back to the default when the saved
    /// one is absent -- which happens whenever a virtual display driver is
    /// restarted or a monitor is unplugged.
    /// </summary>
    public MonitorInfo? ResolveMonitor(out bool usedFallback)
    {
        var monitors = MonitorEnumerator.Enumerate();
        var found = string.IsNullOrWhiteSpace(MonitorDeviceName)
            ? null
            : MonitorEnumerator.Find(MonitorDeviceName, monitors);
        usedFallback = found is null;
        return found ?? MonitorEnumerator.PickDefault(monitors);
    }

    /// <summary>
    /// Resolve the capture region. An unset or nonsensical region falls back to the
    /// whole monitor, so a fresh install shows something immediately.
    /// </summary>
    public CaptureRegion ResolveRegion(MonitorInfo monitor) =>
        CaptureRegion.TryParse(Region, out var r) && !r.IsEmpty ? r : monitor.Bounds;
}
