using System.Text.Json;
using DesktopPet.Diagnostics;
using DesktopPet.Persistence;

namespace DesktopPet.Character;

public sealed class CharacterProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string profilePath;

    public CharacterProfileStore(string? profilePath = null)
        => this.profilePath = profilePath ?? PetDataPaths.CharacterProfile;

    public CharacterProfile Current { get; private set; } = CharacterProfile.Default;
    public event Action<CharacterProfile>? Changed;

    public async Task<CharacterProfile> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(profilePath) ?? PetDataPaths.Root);
            if (!File.Exists(profilePath)) return Current;
            var json = await File.ReadAllTextAsync(profilePath, cancellationToken).ConfigureAwait(false);
            Current = (JsonSerializer.Deserialize<CharacterProfile>(json, JsonOptions) ?? CharacterProfile.Default).Normalize();
            return Current;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Error("Character profile could not be loaded; defaults remain active", exception);
            return Current;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SaveAsync(CharacterProfile profile, CancellationToken cancellationToken = default)
    {
        var normalized = profile.Normalize();
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(profilePath) ?? PetDataPaths.Root);
            var temporary = profilePath + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(normalized, JsonOptions), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, profilePath, true);
            Current = normalized;
        }
        finally
        {
            gate.Release();
        }
        Changed?.Invoke(normalized);
    }
}
