using System.IO;
using System.IO.Ports;
using System.Management;
using System.Text;

namespace SanaToys.StackChan;

/// <summary>
/// USB 시리얼로 StackChan 펌웨어의 PC 오디오 브리지(firmware-patches 참고)와 프레임을 주고받습니다.
/// 프레임: A5 5A | type | len(u16 LE) | payload | xor8(payload).
/// PC가 1초마다 하트비트를 보내는 동안 기기는 마이크·스피커 대신 PC를 사용하고, 3초간 끊기면 스스로 복귀합니다.
/// </summary>
public sealed class UsbBridge : IDisposable
{
    private const byte Magic0 = 0xA5, Magic1 = 0x5A;
    private enum Frame : byte { AudioOut = 0x01, Json = 0x02, State = 0x03, Hello = 0x04, PcHello = 0x80, PcAudioIn = 0x81, PcCommand = 0x82 }

    private SerialPort? port;
    private CancellationTokenSource? cts;
    private readonly SemaphoreSlim tx = new(1, 1);
    private readonly Utf8JsonOptions json = new();

    public bool Open => port?.IsOpen == true;
    public string? PortName { get; private set; }
    /// <summary>기기가 HELLO로 응답해 브리지가 살아 있음을 확인한 상태.</summary>
    public bool DeviceReady { get; private set; }
    public DateTime LastDeviceFrame { get; private set; }

    /// <summary>서버→기기 음성(Opus). sampleRate, frameMs, opus bytes.</summary>
    public event Action<int, int, byte[]>? AudioOut;
    /// <summary>tts/stt/llm/state/hello JSON 문자열.</summary>
    public event Action<string>? Json;
    public event Action<string>? State;
    /// <summary>포트를 연 뒤 5초 안에 기기 프레임이 없을 때. 브리지 펌웨어가 아닌 기기이므로 호출자는 포트를 닫아야 합니다.</summary>
    public event Action? NoResponse;

    /// <summary>ESP32-S3 USB Serial/JTAG(VID 303A PID 1001) 또는 TinyUSB CDC(PID 4001) 인터페이스 0의 COM 포트를 찾습니다.</summary>
    public static string? FindPort()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\\\VID_303A&PID_1001%' OR PNPDeviceID LIKE 'USB\\\\VID_303A&PID_4001&MI_00%'");
            foreach (var device in searcher.Get())
            {
                var name = device["Name"] as string ?? "";
                int start = name.LastIndexOf("(COM", StringComparison.OrdinalIgnoreCase);
                if (start < 0) continue;
                int end = name.IndexOf(')', start);
                if (end > start) return name[(start + 1)..end];
            }
        }
        catch (ManagementException) { }
        return null;
    }

    public void Connect(string portName)
    {
        Disconnect();
        // DTR/RTS를 올리면 ESP32-S3가 리셋되므로 둘 다 내린 채로 엽니다.
        port = new SerialPort(portName, 921600) { DtrEnable = false, RtsEnable = false, ReadTimeout = 200, WriteTimeout = 500, ReadBufferSize = 1 << 16, WriteBufferSize = 1 << 16 };
        port.Open();
        PortName = portName;
        cts = new CancellationTokenSource();
        _ = Task.Run(() => ReadLoop(port, cts.Token));
        _ = Task.Run(() => HeartbeatLoop(cts.Token));
        State?.Invoke($"USB 포트 {portName} 열림 · 기기 응답 대기");
    }

    private async Task HeartbeatLoop(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            int silent = 0;
            do {
                await Send(Frame.PcHello, ReadOnlyMemory<byte>.Empty);
                if (!DeviceReady && ++silent >= 5) { NoResponse?.Invoke(); return; }
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { State?.Invoke($"USB 전송 오류: {e.Message}"); }
    }

    private void ReadLoop(SerialPort serial, CancellationToken token)
    {
        var buffer = new byte[4096];
        int state = 0, type = 0, length = 0, got = 0;
        byte[] payload = [];
        while (!token.IsCancellationRequested && serial.IsOpen)
        {
            int n;
            try { n = serial.Read(buffer, 0, buffer.Length); }
            catch (TimeoutException) { if (DeviceReady && DateTime.Now - LastDeviceFrame > TimeSpan.FromSeconds(4)) { DeviceReady = false; State?.Invoke("기기 응답 없음 · 펌웨어에 브리지가 없거나 AI Agent가 꺼져 있습니다"); } continue; }
            catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { State?.Invoke($"USB 끊김: {e.Message}"); break; }
            for (int i = 0; i < n; i++)
            {
                byte b = buffer[i];
                switch (state)
                {
                    case 0: if (b == Magic0) state = 1; break;
                    case 1: state = b == Magic1 ? 2 : b == Magic0 ? 1 : 0; break;
                    case 2: type = b; state = 3; break;
                    case 3: length = b; state = 4; break;
                    case 4: length |= b << 8; if (length > 4096) { state = 0; break; } payload = new byte[length]; got = 0; state = length == 0 ? 6 : 5; break;
                    case 5: payload[got++] = b; if (got == length) state = 6; break;
                    case 6:
                        byte x = 0; foreach (var p in payload) x ^= p;
                        if (x == b) Handle((Frame)type, payload);
                        state = 0; break;
                }
            }
        }
    }

    private void Handle(Frame frame, byte[] payload)
    {
        LastDeviceFrame = DateTime.Now;
        if (!DeviceReady) { DeviceReady = true; State?.Invoke("기기 브리지 활성 · PC 마이크/스피커 사용 중"); }
        switch (frame)
        {
            case Frame.AudioOut when payload.Length > 6:
                int sampleRate = BitConverter.ToInt32(payload, 0), frameMs = BitConverter.ToUInt16(payload, 4);
                AudioOut?.Invoke(sampleRate, frameMs, payload[6..]);
                break;
            case Frame.Json: case Frame.State: case Frame.Hello:
                Json?.Invoke(Encoding.UTF8.GetString(payload));
                break;
        }
    }

    public Task SendAudio(byte[] opus) => Send(Frame.PcAudioIn, opus);
    public Task SendCommand(string cmd, string? text = null) =>
        Send(Frame.PcCommand, Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { cmd, text }, json.Options)));

    private async Task Send(Frame frame, ReadOnlyMemory<byte> payload)
    {
        var p = port; if (p is null || !p.IsOpen) throw new InvalidOperationException("USB 포트가 열려 있지 않습니다.");
        var frameBytes = new byte[6 + payload.Length];
        frameBytes[0] = Magic0; frameBytes[1] = Magic1; frameBytes[2] = (byte)frame;
        frameBytes[3] = (byte)(payload.Length & 0xFF); frameBytes[4] = (byte)(payload.Length >> 8);
        payload.CopyTo(frameBytes.AsMemory(5));
        byte x = 0; foreach (var b in payload.Span) x ^= b;
        frameBytes[^1] = x;
        if (disposed) return;
        await tx.WaitAsync();
        try { if (!disposed && p.IsOpen) p.Write(frameBytes, 0, frameBytes.Length); }
        finally { if (!disposed) tx.Release(); }
    }

    public void Disconnect()
    {
        cts?.Cancel(); cts = null;
        var p = port; port = null;
        if (p is not null) { try { p.Close(); } catch { } p.Dispose(); }
        if (PortName is not null) State?.Invoke("USB 브리지 닫힘 · 기기는 3초 후 자체 마이크/스피커로 복귀");
        PortName = null; DeviceReady = false;
    }

    private bool disposed;
    public void Dispose() { Disconnect(); disposed = true; tx.Dispose(); }

    private sealed class Utf8JsonOptions
    {
        public System.Text.Json.JsonSerializerOptions Options { get; } = new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };
    }
}
