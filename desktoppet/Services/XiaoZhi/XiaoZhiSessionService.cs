using DesktopPet.Configuration;
using DesktopPet.Diagnostics;

namespace DesktopPet.Services.XiaoZhi;

public sealed class XiaoZhiSessionService : IAsyncDisposable
{
    private readonly XiaoZhiConfig config;
    private readonly CancellationTokenSource lifetime = new();
    private readonly XiaoZhiConnection connection;
    private readonly OfficialXiaoZhiBootstrapClient bootstrap;
    private readonly SemaphoreSlim startGate = new(1, 1);
    private Task? backgroundConnection;

    public XiaoZhiSessionService(XiaoZhiConfig config, AudioConfig? audioConfig = null)
    {
        this.config = config;
        connection = new XiaoZhiConnection();
        bootstrap = new OfficialXiaoZhiBootstrapClient(config);
        Voice = new XiaoZhiVoiceCoordinator(connection, audioConfig ?? AppConfig.Default.Audio);
    }

    public XiaoZhiConnection Connection => connection;
    public XiaoZhiVoiceCoordinator Voice { get; }
    public XiaoZhiBootstrapResult? LastBootstrap { get; private set; }
    public event Action<XiaoZhiBootstrapResult>? BootstrapChanged;

    public void Start()
    {
        if (!config.ConnectOnStartup || backgroundConnection is not null) return;
        backgroundConnection = RunStartupSafeAsync(lifetime.Token);
    }

    private async Task RunStartupSafeAsync(CancellationToken cancellationToken)
    {
        try { await ProvisionAndRunAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) { AppLog.Error("Official XiaoZhi startup provisioning failed; local pet remains active", exception); }
    }

    public async Task<XiaoZhiBootstrapResult> ProvisionAsync(CancellationToken cancellationToken)
    {
        var result = await bootstrap.BootstrapAsync(cancellationToken).ConfigureAwait(false);
        LastBootstrap = result;
        BootstrapChanged?.Invoke(result);
        if (result.Activation is not { Required: true } && result.WebSocket is { ProtocolVersion: 1 } websocket)
        {
            connection.Configure(new XiaoZhiConnectionOptions(websocket.Endpoint, websocket.Token,
                result.Identity.DeviceId, result.Identity.ClientId, websocket.ProtocolVersion));
        }
        return result;
    }

    public async Task ConnectOfficialCloudAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await startGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (backgroundConnection is { IsCompleted: false }) return;
            await ProvisionActivationAndConnectionAsync(linked.Token).ConfigureAwait(false);
            if (!connection.IsConfigured) return;
            backgroundConnection = RunConnectionLoopAsync(lifetime.Token);
        }
        finally
        {
            startGate.Release();
        }
    }

    private async Task ProvisionAndRunAsync(CancellationToken cancellationToken)
    {
        await ProvisionActivationAndConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (connection.IsConfigured) await RunConnectionLoopAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ProvisionActivationAndConnectionAsync(CancellationToken cancellationToken)
    {
        var result = await ProvisionAsync(cancellationToken).ConfigureAwait(false);
        if (result.Activation is not { Required: true }) return;

        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(Math.Clamp(result.Activation.TimeoutMilliseconds, 30000, 300000));
        while (DateTimeOffset.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            var status = await bootstrap.PollActivationV1Async(result.Identity, cancellationToken).ConfigureAwait(false);
            if (status == XiaoZhiActivationPollResult.Activated)
            {
                await ProvisionAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            if (status == XiaoZhiActivationPollResult.Rejected) return;
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunConnectionLoopAsync(CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await connection.ConnectAsync(cancellationToken).ConfigureAwait(false);
                delay = TimeSpan.FromSeconds(2);
                await connection.WaitForDisconnectAsync(cancellationToken).ConfigureAwait(false);
                if (!config.AutoReconnect) return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                AppLog.Error("XiaoZhi connection attempt failed", exception);
                if (!config.AutoReconnect) return;
            }
            try { await connection.DisconnectAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception exception) { AppLog.Error("XiaoZhi connection cleanup failed", exception); }
            connection.ReportReconnecting();
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
        }
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        await startGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        startGate.Release();
        if (backgroundConnection is not null)
        {
            try { await backgroundConnection.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        await Voice.DisposeAsync().ConfigureAwait(false);
        await connection.DisposeAsync().ConfigureAwait(false);
        bootstrap.Dispose();
        startGate.Dispose();
        lifetime.Dispose();
    }
}
