using System.Text;

namespace DesktopPet.Diagnostics;

public static class AppLog
{
    private static readonly object Gate = new();
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopPet", "Logs");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "desktop-pet.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message, Exception exception) => Write("ERROR", $"{message}{Environment.NewLine}{exception}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DirectoryPath);
                File.AppendAllText(FilePath, $"{DateTimeOffset.Now:O} [{level}] {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"DesktopPet logging failed: {exception.Message}");
        }
    }
}
