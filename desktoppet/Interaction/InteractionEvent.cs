using System.Numerics;

namespace DesktopPet.Interaction;

public enum InteractionKind
{
    PointerEnter,
    PointerLeave,
    PointerDown,
    PointerUp,
    Click,
    DoubleClick,
    DragStart,
    Drag,
    DragEnd
}

public enum PointerButton
{
    Left,
    Right,
    Middle
}

public readonly record struct InteractionEvent(
    InteractionKind Kind,
    BodyRegion BodyRegion,
    Vector2 LocalPointerPosition,
    Vector2 ScreenPointerPosition,
    Vector2 PointerVelocity,
    float DragDistance,
    double DurationSeconds,
    PointerButton Button);
