using System.Security.Cryptography;
using System.Text.Json;
using DesktopPet.Persistence;

namespace DesktopPet.Services.XiaoZhi;

public sealed record XiaoZhiDeviceIdentity(string DeviceId, string ClientId)
{
    public static XiaoZhiDeviceIdentity Create()
    {
        Span<byte> mac = stackalloc byte[6];
        RandomNumberGenerator.Fill(mac);
        mac[0] = (byte)((mac[0] | 0x02) & 0xFE); // locally administered, unicast MAC-format identifier
        var deviceId = string.Join(':', mac.ToArray().Select(value => value.ToString("x2")));
        return new XiaoZhiDeviceIdentity(deviceId, Guid.NewGuid().ToString("D"));
    }
}

public sealed class XiaoZhiDeviceIdentityStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string identityPath;

    public XiaoZhiDeviceIdentityStore(string? identityPath = null)
        => this.identityPath = identityPath ?? PetDataPaths.XiaoZhiIdentity;

    public async Task<XiaoZhiDeviceIdentity> GetOrCreateAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(identityPath) ?? PetDataPaths.Root);
            if (File.Exists(identityPath))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(identityPath, cancellationToken).ConfigureAwait(false);
                    var existing = JsonSerializer.Deserialize<XiaoZhiDeviceIdentity>(json, JsonOptions);
                    if (existing is not null && IsMac(existing.DeviceId) && Guid.TryParse(existing.ClientId, out _)) return existing;
                }
                catch (JsonException)
                {
                    // Corrupt identity is replaced once, then remains persistent.
                }
            }
            var created = XiaoZhiDeviceIdentity.Create();
            var temporary = identityPath + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(created, JsonOptions), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, identityPath, true);
            return created;
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool IsMac(string value)
        => value.Length == 17 && value.Where((_, index) => index % 3 == 2).All(character => character == ':') &&
           value.Split(':').All(part => part.Length == 2 && byte.TryParse(part, System.Globalization.NumberStyles.HexNumber, null, out _));
}
