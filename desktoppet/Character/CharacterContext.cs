namespace DesktopPet.Character;

public sealed record CharacterContext(string Text, DateTimeOffset BuiltAt);

public sealed class CharacterContextBuilder
{
    public CharacterContext Build(CharacterProfile profile, CharacterMemorySnapshot memory, CharacterRuntimeState current)
    {
        var lastSeen = memory.LastSeen is null
            ? "사용자와의 이전 만남 기록이 없다."
            : $"사용자를 마지막으로 본 시각은 {memory.LastSeen.Value.LocalDateTime:g}이다.";
        var text = $"""
            이름: {profile.Name}
            Persona: {profile.Persona}
            말투: {profile.SpeechStyle}
            응답 방식: {profile.ResponseStyle}
            응답 길이 단계: {profile.ResponseLength}/5
            관계 단계: {memory.RelationshipStage}
            호감도: {memory.Affection:0.##}, 신뢰: {memory.Trust:0.##}, 짜증: {memory.Annoyance:0.##}
            상호작용 수: 전체 {memory.InteractionCount}, 머리 {memory.HeadInteractionCount}, 얼굴 {memory.FaceInteractionCount}, 드래그 {memory.DragCount}
            {lastSeen}
            최근 대화 요약: {memory.RecentConversationSummary ?? "없음"}
            현재 상태: {current.BaseState}, 현재 표정: {current.Expression}
            """;
        return new CharacterContext(text, DateTimeOffset.UtcNow);
    }
}

public sealed record CharacterRuntimeState(string BaseState, string Expression);
