using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using DesktopPet.Configuration;

namespace DesktopPet.Services.XiaoZhi;

public sealed class OfficialXiaoZhiBootstrapClient : IDisposable
{
    private readonly XiaoZhiConfig config;
    private readonly XiaoZhiDeviceIdentityStore identityStore;
    private readonly HttpClient http;
    private bool disposed;

    public OfficialXiaoZhiBootstrapClient(XiaoZhiConfig config, XiaoZhiDeviceIdentityStore? identityStore = null, HttpMessageHandler? handler = null)
    {
        this.config = config;
        this.identityStore = identityStore ?? new XiaoZhiDeviceIdentityStore();
        http = handler is null ? new HttpClient() : new HttpClient(handler, true);
        http.Timeout = TimeSpan.FromSeconds(12);
    }

    public async Task<XiaoZhiBootstrapResult> BootstrapAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var identity = await identityStore.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
        using var request = BuildRequest(HttpMethod.Post, new Uri(config.OfficialOtaEndpoint), identity);
        request.Content = JsonContent.Create(CreateDesktopSystemInfo(identity));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return ParseBootstrap(document.RootElement, identity);
    }

    public async Task<XiaoZhiActivationPollResult> PollActivationV1Async(XiaoZhiDeviceIdentity identity, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var activationUri = new Uri(new Uri(config.OfficialOtaEndpoint.EndsWith('/') ? config.OfficialOtaEndpoint : config.OfficialOtaEndpoint + "/"), "activate");
        using var request = BuildRequest(HttpMethod.Post, activationUri, identity);
        request.Content = JsonContent.Create(new { });
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        return response.StatusCode switch
        {
            HttpStatusCode.OK => XiaoZhiActivationPollResult.Activated,
            HttpStatusCode.Accepted => XiaoZhiActivationPollResult.Pending,
            _ => XiaoZhiActivationPollResult.Rejected
        };
    }

    private HttpRequestMessage BuildRequest(HttpMethod method, Uri uri, XiaoZhiDeviceIdentity identity)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.TryAddWithoutValidation("Activation-Version", "1");
        request.Headers.TryAddWithoutValidation("Device-Id", identity.DeviceId);
        request.Headers.TryAddWithoutValidation("Client-Id", identity.ClientId);
        request.Headers.TryAddWithoutValidation("User-Agent", $"desktop-pet/{AppVersion}");
        request.Headers.TryAddWithoutValidation("Accept-Language", "ko-KR");
        return request;
    }

    private static object CreateDesktopSystemInfo(XiaoZhiDeviceIdentity identity) => new
    {
        version = 2,
        language = "ko-KR",
        flash_size = 0,
        minimum_free_heap_size = "0",
        mac_address = identity.DeviceId,
        uuid = identity.ClientId,
        chip_model_name = "windows-x64",
        chip_info = new { model = 0, cores = Environment.ProcessorCount, revision = 0, features = 0 },
        application = new
        {
            name = "desktop-pet",
            version = AppVersion,
            compile_time = DateTimeOffset.UtcNow.ToString("O"),
            idf_version = "not-applicable",
            elf_sha256 = ""
        },
        partition_table = Array.Empty<object>(),
        ota = new { label = "desktop" },
        display = new { monochrome = false, width = 410, height = 615 },
        board = new { type = "desktop", name = "desktop-pet-winui", manufacturer = "local", mac = identity.DeviceId }
    };

    private static XiaoZhiBootstrapResult ParseBootstrap(JsonElement root, XiaoZhiDeviceIdentity identity)
    {
        XiaoZhiActivationInfo? activation = null;
        if (root.TryGetProperty("activation", out var activationElement) && activationElement.ValueKind == JsonValueKind.Object)
        {
            activation = new XiaoZhiActivationInfo(
                ReadString(activationElement, "code"), ReadString(activationElement, "message"),
                ReadString(activationElement, "challenge"), ReadInt(activationElement, "timeout_ms", 30000));
        }
        XiaoZhiWebSocketSettings? websocket = null;
        if (root.TryGetProperty("websocket", out var websocketElement) && websocketElement.ValueKind == JsonValueKind.Object &&
            Uri.TryCreate(ReadString(websocketElement, "url"), UriKind.Absolute, out var endpoint) && endpoint.Scheme is "ws" or "wss" &&
            ReadString(websocketElement, "token") is { Length: > 0 } token)
        {
            websocket = new XiaoZhiWebSocketSettings(endpoint, token, ReadInt(websocketElement, "version", configFallback: 1));
        }
        return new XiaoZhiBootstrapResult(identity, activation, websocket);
    }

    private static string? ReadString(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static int ReadInt(JsonElement parent, string name, int configFallback)
        => parent.TryGetProperty(name, out var value) && value.TryGetInt32(out var result) ? result : configFallback;
    private static string AppVersion => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        http.Dispose();
    }
}
