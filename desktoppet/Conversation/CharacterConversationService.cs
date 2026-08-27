using DesktopPet.Character;
using DesktopPet.Diagnostics;

namespace DesktopPet.Conversation;

public sealed class CharacterConversationService(
    CharacterProfileStore profiles,
    CharacterMemoryDatabase memory,
    CharacterContextBuilder contextBuilder,
    ITextConversationBackend backend)
{
    public string BackendName => backend.Name;

    public async Task<string> SendAsync(string text, CancellationToken cancellationToken = default)
    {
        var normalized = text.Trim();
        if (normalized.Length == 0) return string.Empty;
        if (normalized.Length > 2000) normalized = normalized[..2000];
        var profile = profiles.Current;
        var snapshot = await memory.ReadSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var context = contextBuilder.Build(profile, snapshot, new CharacterRuntimeState("Chatting", "happy"));
        var reply = await backend.ReplyAsync(normalized, profile, context, cancellationToken).ConfigureAwait(false);
        try
        {
            await memory.SaveConversationSummaryAsync($"사용자: {Clip(normalized, 180)} / {profile.Name}: {Clip(reply, 180)}",
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            AppLog.Error("Conversation worked, but its local summary could not be stored", exception);
        }
        return reply;
    }

    private static string Clip(string value, int maximum)
        => value.Length <= maximum ? value : value[..maximum] + "…";
}
