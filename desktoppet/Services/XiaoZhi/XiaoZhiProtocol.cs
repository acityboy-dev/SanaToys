using System.Text.Json;
using DesktopPet.Audio;

namespace DesktopPet.Services.XiaoZhi;

public static class XiaoZhiProtocol
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static byte[] CreateHello(int protocolVersion, AudioFormat format, bool supportsMcp)
        => JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "hello",
            version = protocolVersion,
            features = new { mcp = supportsMcp },
            transport = "websocket",
            audio_params = new
            {
                format = "opus",
                sample_rate = format.SampleRate,
                channels = format.Channels,
                frame_duration = format.FrameDurationMilliseconds
            }
        }, JsonOptions);

    public static byte[] CreateListen(string? sessionId, string state, string? mode = null)
        => JsonSerializer.SerializeToUtf8Bytes(new
        {
            session_id = sessionId,
            type = "listen",
            state,
            mode
        }, JsonOptions);

    public static byte[] CreateWakeWordDetected(string? sessionId, string wakeWord)
        => JsonSerializer.SerializeToUtf8Bytes(new { session_id = sessionId, type = "listen", state = "detect", text = wakeWord }, JsonOptions);

    public static byte[] CreateAbort(string? sessionId, string reason)
        => JsonSerializer.SerializeToUtf8Bytes(new { session_id = sessionId, type = "abort", reason }, JsonOptions);

    public static byte[] CreateMcp(string? sessionId, JsonElement payload)
        => JsonSerializer.SerializeToUtf8Bytes(new { session_id = sessionId, type = "mcp", payload }, JsonOptions);
}
