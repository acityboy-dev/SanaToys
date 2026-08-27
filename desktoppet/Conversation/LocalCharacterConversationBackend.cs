using DesktopPet.Character;

namespace DesktopPet.Conversation;

/// <summary>
/// Offline, silent fallback.  This is deliberately not presented as an LLM or
/// as XiaoZhi: the official XiaoZhi protocol has no general typed-message frame.
/// </summary>
public sealed class LocalCharacterConversationBackend : ITextConversationBackend
{
    public string Name => "로컬 캐릭터 응답";

    public Task<string> ReplyAsync(string userText, CharacterProfile profile, CharacterContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = userText.Trim();
        var reply = text switch
        {
            _ when text.Length == 0 => "응? 할 말이 있으면 적어 줘.",
            _ when ContainsAny(text, "안녕", "하이", "hello", "hi") => $"안녕! {profile.Name} 여기 있어.",
            _ when ContainsAny(text, "이름", "누구") => $"나는 {profile.Name}. 네 바탕화면에서 같이 지내는 중이야.",
            _ when ContainsAny(text, "고마워", "감사") => "나도 고마워. 그런 말은 꽤 오래 기억하고 싶네.",
            _ when ContainsAny(text, "잘 자", "졸려", "피곤") => "오늘은 여기까지만 해도 괜찮아. 푹 쉬어.",
            _ when text.EndsWith('?') || text.EndsWith('？') => $"‘{Clip(text, 44)}’에 대해서는 조금 더 생각해 보고 싶어. 지금은 네 말을 잘 들었다고 답할게.",
            _ => $"응, 들었어. ‘{Clip(text, 52)}’ — 기억해 둘게."
        };
        return Task.FromResult(reply);
    }

    private static bool ContainsAny(string source, params string[] values)
        => values.Any(value => source.Contains(value, StringComparison.OrdinalIgnoreCase));

    private static string Clip(string value, int maximum)
        => value.Length <= maximum ? value : value[..maximum] + "…";
}
