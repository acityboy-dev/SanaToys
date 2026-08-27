using DesktopPet.Character;

namespace DesktopPet.Services.XiaoZhi;

public sealed class XiaoZhiCharacterBridge : IDisposable
{
    private readonly XiaoZhiConnection connection;
    private readonly CharacterCommandQueue commands;

    public XiaoZhiCharacterBridge(XiaoZhiConnection connection, CharacterCommandQueue commands)
    {
        this.connection = connection;
        this.commands = commands;
        connection.StateChanged += OnStateChanged;
        connection.MessageReceived += OnMessage;
    }

    private void OnStateChanged(XiaoZhiConnectionState state)
    {
        commands.SetBaseState(state switch
        {
            XiaoZhiConnectionState.Listening => CharacterBaseState.Listening,
            XiaoZhiConnectionState.Thinking => CharacterBaseState.Thinking,
            XiaoZhiConnectionState.Speaking => CharacterBaseState.Talking,
            _ => CharacterBaseState.Idle
        });
    }

    private void OnMessage(XiaoZhiServerMessage message)
    {
        if (!message.Type.Equals("llm", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(message.Emotion)) return;
        var expression = message.Emotion.ToLowerInvariant() switch
        {
            "happy" or "laughing" => "happy",
            "sad" or "crying" => "cry",
            "angry" or "annoyed" or "pout" => "pout",
            "shy" or "embarrassed" => "shame",
            _ => "normal"
        };
        commands.PlayExpression(expression, 1.5);
    }

    public void Dispose()
    {
        connection.StateChanged -= OnStateChanged;
        connection.MessageReceived -= OnMessage;
    }
}
