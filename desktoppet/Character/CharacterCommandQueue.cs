using System.Collections.Concurrent;

namespace DesktopPet.Character;

public enum CharacterCommandKind
{
    SetBaseState,
    PlayExpression
}

public readonly record struct CharacterCommand(CharacterCommandKind Kind, CharacterBaseState BaseState, string? Expression, double DurationSeconds);

public sealed class CharacterCommandQueue
{
    private readonly ConcurrentQueue<CharacterCommand> queue = new();
    public void SetBaseState(CharacterBaseState state) => queue.Enqueue(new(CharacterCommandKind.SetBaseState, state, null, 0));
    public void PlayExpression(string expression, double durationSeconds) => queue.Enqueue(new(CharacterCommandKind.PlayExpression, default, expression, durationSeconds));
    public bool TryDequeue(out CharacterCommand command) => queue.TryDequeue(out command);
}
