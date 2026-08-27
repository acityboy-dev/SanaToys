using System.Text.Json;

namespace DesktopPet.Services.XiaoZhi;

public static class XiaoZhiMessageParser
{
    public static bool TryParse(ReadOnlySpan<byte> utf8Json, out XiaoZhiServerMessage? message)
    {
        message = null;
        try
        {
            using var document = JsonDocument.Parse(utf8Json.ToArray());
            var root = document.RootElement;
            if (!TryString(root, "type", out var type) || string.IsNullOrWhiteSpace(type)) return false;
            TryString(root, "session_id", out var sessionId);
            TryString(root, "state", out var state);
            TryString(root, "text", out var text);
            TryString(root, "emotion", out var emotion);
            TryString(root, "transport", out var transport);

            XiaoZhiAudioParameters? audio = null;
            if (root.TryGetProperty("audio_params", out var audioElement) && audioElement.ValueKind == JsonValueKind.Object)
            {
                TryString(audioElement, "format", out var audioFormat);
                audio = new XiaoZhiAudioParameters(
                    audioFormat ?? "opus",
                    TryInt(audioElement, "sample_rate", 16000),
                    TryInt(audioElement, "channels", 1),
                    TryInt(audioElement, "frame_duration", 60));
            }

            JsonElement? payload = root.TryGetProperty("payload", out var payloadElement) ? payloadElement.Clone() : null;
            message = new XiaoZhiServerMessage(type!, sessionId, state, text, emotion, transport, audio, payload);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryString(JsonElement element, string property, out string? value)
    {
        value = null;
        if (!element.TryGetProperty(property, out var child) || child.ValueKind != JsonValueKind.String) return false;
        value = child.GetString();
        return true;
    }

    private static int TryInt(JsonElement element, string property, int fallback)
        => element.TryGetProperty(property, out var child) && child.TryGetInt32(out var value) ? value : fallback;
}
