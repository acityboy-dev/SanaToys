using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using DesktopPet.Audio;
using DesktopPet.Configuration;
using DesktopPet.Diagnostics;

namespace DesktopPet.Services.XiaoZhi;

public sealed class XiaoZhiConnection : IAsyncDisposable
{
    private const int MaximumMessageBytes = 1024 * 1024;
    private readonly SemaphoreSlim sendGate = new(1, 1);
    private readonly SemaphoreSlim lifecycleGate = new(1, 1);
    private readonly AudioFormat uploadFormat = new(16000, 1, 60);
    private ClientWebSocket? socket;
    private CancellationTokenSource? lifetime;
    private Task? receiveTask;
    private TaskCompletionSource<bool>? helloReceived;
    private TaskCompletionSource<bool> disconnected = CompletedSignal();
    private XiaoZhiConnectionOptions? options;
    private bool disposed;

    public XiaoZhiConnection() { }

    public event Action<XiaoZhiConnectionState>? StateChanged;
    public event Action<XiaoZhiServerMessage>? MessageReceived;
    public event Action<ReadOnlyMemory<byte>>? AudioPacketReceived;
    public XiaoZhiConnectionState State { get; private set; } = XiaoZhiConnectionState.Disconnected;
    public string? SessionId { get; private set; }
    public XiaoZhiAudioParameters? NegotiatedAudio { get; private set; }
    public bool IsConfigured => options is { Endpoint.Scheme: "ws" or "wss", ProtocolVersion: 1 } configured &&
        !string.IsNullOrWhiteSpace(configured.Token) && !string.IsNullOrWhiteSpace(configured.DeviceId) &&
        !string.IsNullOrWhiteSpace(configured.ClientId);

    public void Configure(XiaoZhiConnectionOptions value)
    {
        if (State is not (XiaoZhiConnectionState.Disconnected or XiaoZhiConnectionState.Error))
            throw new InvalidOperationException("Disconnect XiaoZhi before replacing OTA-provisioned settings.");
        options = value;
    }

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!IsConfigured) throw new InvalidOperationException("XiaoZhi endpoint/device/client settings are incomplete or unsupported.");
        var activeOptions = options!;
        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        ClientWebSocket? client = null;
        try
        {
            if (socket?.State == WebSocketState.Open && State is not (XiaoZhiConnectionState.Error or XiaoZhiConnectionState.Disconnected)) return;
            await DisconnectCoreAsync(CancellationToken.None).ConfigureAwait(false);
            SetState(XiaoZhiConnectionState.Connecting);
            client = new ClientWebSocket();
            var authorization = activeOptions.Token.Contains(' ') ? activeOptions.Token : $"Bearer {activeOptions.Token}";
            client.Options.SetRequestHeader("Authorization", authorization);
            client.Options.SetRequestHeader("Protocol-Version", activeOptions.ProtocolVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
            client.Options.SetRequestHeader("Device-Id", activeOptions.DeviceId);
            client.Options.SetRequestHeader("Client-Id", activeOptions.ClientId);
            client.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

            lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await client.ConnectAsync(activeOptions.Endpoint, timeout.Token).ConfigureAwait(false);
            socket = client;
            disconnected = NewSignal();
            helloReceived = NewSignal();
            receiveTask = ReceiveLoopAsync(client, lifetime.Token);
            await SendTextAsync(XiaoZhiProtocol.CreateHello(activeOptions.ProtocolVersion, uploadFormat, true), lifetime.Token).ConfigureAwait(false);
            SetState(XiaoZhiConnectionState.SessionStarting);
            await helloReceived.Task.WaitAsync(TimeSpan.FromSeconds(10), lifetime.Token).ConfigureAwait(false);
            SetState(XiaoZhiConnectionState.Connected);
            client = null;
        }
        catch
        {
            lifetime?.Cancel();
            if (client is not null && !ReferenceEquals(socket, client)) client.Dispose();
            if (client is not null && ReferenceEquals(socket, client))
            {
                socket = null;
                client.Dispose();
            }
            receiveTask = null;
            lifetime?.Dispose();
            lifetime = null;
            SetState(XiaoZhiConnectionState.Error);
            throw;
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    public Task WaitForDisconnectAsync(CancellationToken cancellationToken)
        => disconnected.Task.WaitAsync(cancellationToken);

    public Task SendListenAsync(string state, string? mode, CancellationToken cancellationToken)
        => SendTextAsync(XiaoZhiProtocol.CreateListen(SessionId, state, mode), cancellationToken);

    public Task SendAbortAsync(string reason, CancellationToken cancellationToken)
        => SendTextAsync(XiaoZhiProtocol.CreateAbort(SessionId, reason), cancellationToken);

    public Task SendAudioAsync(ReadOnlyMemory<byte> opusPacket, CancellationToken cancellationToken)
    {
        if (options?.ProtocolVersion != 1) throw new NotSupportedException("Only official raw-Opus protocol v1 is enabled until v2/v3 byte order is verified from source.");
        return SendAsync(opusPacket, WebSocketMessageType.Binary, cancellationToken);
    }

    public Task SendTextAsync(ReadOnlyMemory<byte> utf8Json, CancellationToken cancellationToken)
        => SendAsync(utf8Json, WebSocketMessageType.Text, cancellationToken);

    internal void ReportLocalListening(bool isListening)
    {
        if (isListening) SetState(XiaoZhiConnectionState.Listening);
        else if (State == XiaoZhiConnectionState.Listening) SetState(XiaoZhiConnectionState.Connected);
    }

    internal void ReportReconnecting() => SetState(XiaoZhiConnectionState.Reconnecting);

    private async Task SendAsync(ReadOnlyMemory<byte> payload, WebSocketMessageType type, CancellationToken cancellationToken)
    {
        var client = socket ?? throw new InvalidOperationException("XiaoZhi WebSocket is not connected.");
        await sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await client.SendAsync(payload, type, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            sendGate.Release();
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket client, CancellationToken cancellationToken)
    {
        var receiveBuffer = ArrayPool<byte>.Shared.Rent(16384);
        var messageBuffer = new ArrayBufferWriter<byte>(16384);
        try
        {
            while (!cancellationToken.IsCancellationRequested && client.State == WebSocketState.Open)
            {
                messageBuffer.Clear();
                WebSocketReceiveResult result;
                do
                {
                    result = await client.ReceiveAsync(receiveBuffer, cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    if (messageBuffer.WrittenCount + result.Count > MaximumMessageBytes)
                        throw new InvalidDataException("XiaoZhi message exceeded the one-megabyte safety limit.");
                    messageBuffer.Write(receiveBuffer.AsSpan(0, result.Count));
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    AudioPacketReceived?.Invoke(messageBuffer.WrittenMemory.ToArray());
                    continue;
                }

                if (!XiaoZhiMessageParser.TryParse(messageBuffer.WrittenSpan, out var message) || message is null)
                {
                    AppLog.Info("Ignored malformed XiaoZhi JSON message.");
                    continue;
                }
                HandleMessage(message);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            AppLog.Error("XiaoZhi receive loop failed", exception);
            SetState(XiaoZhiConnectionState.Error);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(receiveBuffer);
            if (!disposed && State is not XiaoZhiConnectionState.Error) SetState(XiaoZhiConnectionState.Disconnected);
        }
    }

    private void HandleMessage(XiaoZhiServerMessage message)
    {
        if (message.Type.Equals("hello", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(message.Transport, "websocket", StringComparison.OrdinalIgnoreCase)) return;
            SessionId = message.SessionId;
            NegotiatedAudio = message.AudioParameters;
            helloReceived?.TrySetResult(true);
        }
        else if (message.Type.Equals("stt", StringComparison.OrdinalIgnoreCase)) SetState(XiaoZhiConnectionState.Thinking);
        else if (message.Type.Equals("tts", StringComparison.OrdinalIgnoreCase))
        {
            if (message.State == "start") SetState(XiaoZhiConnectionState.Speaking);
            else if (message.State == "stop") SetState(XiaoZhiConnectionState.Connected);
        }
        MessageReceived?.Invoke(message);
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DisconnectCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    private async Task DisconnectCoreAsync(CancellationToken cancellationToken)
    {
        var client = socket;
        socket = null;
        lifetime?.Cancel();
        if (client is not null)
        {
            try
            {
                if (client.State == WebSocketState.Open)
                    await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "client shutdown", cancellationToken).ConfigureAwait(false);
            }
            catch (WebSocketException exception)
            {
                AppLog.Error("XiaoZhi WebSocket close failed", exception);
            }
            client.Dispose();
        }
        if (receiveTask is not null)
        {
            try { await receiveTask.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is OperationCanceledException or TimeoutException) { }
        }
        receiveTask = null;
        lifetime?.Dispose();
        lifetime = null;
        SetState(XiaoZhiConnectionState.Disconnected);
    }

    private void SetState(XiaoZhiConnectionState state)
    {
        if (State == state) return;
        State = state;
        if (state is XiaoZhiConnectionState.Disconnected or XiaoZhiConnectionState.Error) disconnected.TrySetResult(true);
        StateChanged?.Invoke(state);
    }

    private static TaskCompletionSource<bool> NewSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCompletionSource<bool> CompletedSignal()
    {
        var signal = NewSignal();
        signal.SetResult(true);
        return signal;
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        await DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
        sendGate.Dispose();
        lifecycleGate.Dispose();
    }
}
