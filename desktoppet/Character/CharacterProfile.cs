namespace DesktopPet.Character;

public sealed record CharacterProfile(
    string Name,
    string Persona,
    string SpeechStyle,
    string ResponseStyle,
    int ResponseLength)
{
    public static CharacterProfile Default { get; } = new(
        "Miku",
        "장난기가 많고 사용자에게 친근하게 말하는 데스크톱 캐릭터다. 상호작용의 맥락과 관계 상태를 존중한다.",
        "밝고 자연스러운 반말",
        "다정하지만 과장하지 않고 상황에 맞게 반응",
        3);

    public CharacterProfile Normalize() => this with
    {
        Name = Clean(Name, 80, Default.Name),
        Persona = Clean(Persona, 8000, Default.Persona),
        SpeechStyle = Clean(SpeechStyle, 500, Default.SpeechStyle),
        ResponseStyle = Clean(ResponseStyle, 500, Default.ResponseStyle),
        ResponseLength = Math.Clamp(ResponseLength, 1, 5)
    };

    private static string Clean(string? value, int maximumLength, string fallback)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return normalized.Length <= maximumLength ? normalized : normalized[..maximumLength];
    }
}
