using System.Text.Json;

namespace DesktopPet.Services.XiaoZhi;

public enum XiaoZhiConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    SessionStarting,
    Listening,
    Thinking,
    Speaking,
    Reconnecting,
    Error
}

public readonly record struct XiaoZhiAudioParameters(string Format, int SampleRate, int Channels, int FrameDurationMilliseconds);

public sealed record XiaoZhiConnectionOptions(Uri Endpoint, string Token, string DeviceId, string ClientId, int ProtocolVersion);

public sealed record XiaoZhiServerMessage(
    string Type,
    string? SessionId,
    string? State,
    string? Text,
    string? Emotion,
    string? Transport,
    XiaoZhiAudioParameters? AudioParameters,
    JsonElement? Payload);
