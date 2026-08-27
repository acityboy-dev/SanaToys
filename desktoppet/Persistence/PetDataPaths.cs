namespace DesktopPet.Persistence;

public static class PetDataPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopPet");

    public static string CharacterProfile => Path.Combine(Root, "character-profile.json");
    public static string XiaoZhiIdentity => Path.Combine(Root, "xiaozhi-device.json");
    public static string CharacterMemory => Path.Combine(Root, "character-memory.db");

    public static void EnsureRoot() => Directory.CreateDirectory(Root);
}
