namespace DesktopPet.Character;

public enum CharacterBaseState
{
    Idle,
    Listening,
    Thinking,
    Talking,
    Sleep
}

public sealed class CharacterStateMachine
{
    private string? temporaryExpression;
    private double temporaryUntil;

    public CharacterBaseState BaseState { get; private set; } = CharacterBaseState.Idle;
    public string CurrentExpression => temporaryExpression ?? ExpressionFor(BaseState);

    public void SetBaseState(CharacterBaseState state) => BaseState = state;

    public void PlayReaction(string expression, double elapsedSeconds, double durationSeconds)
    {
        temporaryExpression = expression;
        temporaryUntil = elapsedSeconds + Math.Max(.05, durationSeconds);
    }

    public void Update(double elapsedSeconds)
    {
        if (temporaryExpression is not null && elapsedSeconds >= temporaryUntil) temporaryExpression = null;
    }

    private static string ExpressionFor(CharacterBaseState state) => state switch
    {
        CharacterBaseState.Listening => "happy",
        CharacterBaseState.Thinking => "pout",
        CharacterBaseState.Talking => "happy",
        CharacterBaseState.Sleep => "normal",
        _ => "normal"
    };
}
