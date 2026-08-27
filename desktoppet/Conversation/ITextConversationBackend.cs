using DesktopPet.Character;

namespace DesktopPet.Conversation;

public interface ITextConversationBackend
{
    string Name { get; }
    Task<string> ReplyAsync(string userText, CharacterProfile profile, CharacterContext context,
        CancellationToken cancellationToken);
}
