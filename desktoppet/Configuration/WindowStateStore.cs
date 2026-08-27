using System.Text.Json;
using DesktopPet.Diagnostics;

namespace DesktopPet.Configuration;

public sealed record WindowState(int X, int Y, float UserScale)
{
    private static readonly string StateDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopPet");
    private static readonly string StatePath = Path.Combine(StateDirectory, "window-state.json");

    public static WindowState? TryLoad()
    {
        try
        {
            if (!File.Exists(StatePath)) return null;
            var state = JsonSerializer.Deserialize<WindowState>(File.ReadAllText(StatePath));
            return state is { UserScale: >= .08f and <= 8f } ? state : null;
        }
        catch (Exception exception)
        {
            AppLog.Error("Window state could not be loaded; a recovered default position will be used", exception);
            return null;
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(StateDirectory);
        var temporaryPath = StatePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, StatePath, true);
    }
}
