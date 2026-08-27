using System.Text.Json;
using DesktopPet.Diagnostics;

namespace DesktopPet.Configuration;

public sealed record AppConfig(
    bool AlwaysOnTop,
    WindowConfig Window,
    BreathingConfig Breathing,
    RenderingConfig Rendering,
    PhysicsConfig Physics,
    XiaoZhiConfig XiaoZhi,
    AudioConfig Audio)
{
    public static AppConfig Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Configuration", "config.json");
        try
        {
            return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), JsonOptions) ?? Default;
        }
        catch (Exception exception)
        {
            AppLog.Error("Configuration could not be loaded; safe defaults are active", exception);
            return Default;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    public static AppConfig Default { get; } = new(true, new(410, 615, .08, 8), new(4.2, .0018, .004, 1.25, .18, .47), new(60, 18, 18, 28), new(155, 24, 1, 2600, 180, .00008, .035), new("https://api.tenclass.net/xiaozhi/ota/", 1, true, false), new(false, false, false, "", "", 180));
}

public sealed record WindowConfig(int Width, int Height, double MinScale = .08, double MaxScale = 8);
public sealed record BreathingConfig(double CycleSeconds, double ScaleX, double ScaleY, double PositionY, double SecondaryStrength, double SecondaryRatio);
public sealed record RenderingConfig(
    int TargetFps,
    byte AlphaHitThreshold,
    int DeformationColumns = 12,
    int DeformationRows = 18,
    double LocalDeformationRadiusScale = 1.0);
public sealed record PhysicsConfig(double Stiffness, double Damping, double Mass, double MaxVelocity, double MaxOffset, double StretchStrength, double MaxStretch);
public sealed record XiaoZhiConfig(string OfficialOtaEndpoint, int ProtocolVersion, bool AutoReconnect, bool ConnectOnStartup);
public sealed record AudioConfig(bool EnableCapture, bool EnablePlayback, bool AllowPhysicalOutputDevice, string CaptureDeviceId, string PlaybackDeviceId, int JitterBufferMilliseconds);
