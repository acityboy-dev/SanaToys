namespace DesktopPet.Character;

public sealed record CharacterMemorySnapshot(
    double Affection,
    double Annoyance,
    double Trust,
    long InteractionCount,
    long HeadInteractionCount,
    long FaceInteractionCount,
    long DragCount,
    DateTimeOffset? LastSeen,
    DateTimeOffset? LastInteraction,
    string RelationshipStage,
    string? UserProfile,
    string? RecentConversationSummary)
{
    public static CharacterMemorySnapshot Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, null, null, "new", null, null);
}
