using System.Numerics;

namespace DesktopPet.Interaction;

public sealed class InteractionManager
{
    private const float DragThreshold = 4f;
    private const double DoubleClickSeconds = .34;
    private Vector2 downLocal;
    private Vector2 downScreen;
    private Vector2 previousScreen;
    private double downTime;
    private double previousTime;
    private double previousClickTime = double.NegativeInfinity;
    private Vector2 previousClickScreen;
    private BodyRegion downRegion;

    public event Action<InteractionEvent>? Interaction;
    public bool IsPointerDown { get; private set; }
    public bool IsDragging { get; private set; }
    public bool IsPointerInside { get; private set; }

    public void Enter(BodyRegion region, Vector2 local, Vector2 screen, double time)
    {
        if (IsPointerInside) return;
        IsPointerInside = true;
        downRegion = region;
        Raise(InteractionKind.PointerEnter, local, screen, Vector2.Zero, 0, 0, PointerButton.Left);
        previousTime = time;
    }

    public void Leave(Vector2 local, Vector2 screen, double time)
    {
        if (!IsPointerInside || IsPointerDown) return;
        IsPointerInside = false;
        Raise(InteractionKind.PointerLeave, local, screen, Vector2.Zero, 0, Math.Max(0, time - previousTime), PointerButton.Left);
    }

    public void Begin(BodyRegion region, Vector2 local, Vector2 screen, double time, PointerButton button)
    {
        IsPointerDown = true;
        IsDragging = false;
        downRegion = region;
        downLocal = local;
        downScreen = previousScreen = screen;
        downTime = previousTime = time;
        Raise(InteractionKind.PointerDown, local, screen, Vector2.Zero, 0, 0, button);
    }

    public void Move(Vector2 local, Vector2 screen, double time, PointerButton button)
    {
        if (!IsPointerDown) return;
        var dt = Math.Max(1d / 1000, time - previousTime);
        var velocity = (screen - previousScreen) / (float)dt;
        var distance = Vector2.Distance(screen, downScreen);
        if (!IsDragging && distance >= DragThreshold)
        {
            IsDragging = true;
            Raise(InteractionKind.DragStart, local, screen, velocity, distance, time - downTime, button);
        }
        if (IsDragging) Raise(InteractionKind.Drag, local, screen, velocity, distance, time - downTime, button);
        previousScreen = screen;
        previousTime = time;
    }

    public void End(Vector2 local, Vector2 screen, double time, PointerButton button)
    {
        if (!IsPointerDown) return;
        var dt = Math.Max(1d / 1000, time - previousTime);
        var velocity = (screen - previousScreen) / (float)dt;
        var distance = Vector2.Distance(screen, downScreen);
        var duration = time - downTime;
        if (IsDragging)
        {
            Raise(InteractionKind.DragEnd, local, screen, velocity, distance, duration, button);
        }
        else
        {
            var isDouble = time - previousClickTime <= DoubleClickSeconds &&
                Vector2.DistanceSquared(screen, previousClickScreen) <= 64;
            Raise(isDouble ? InteractionKind.DoubleClick : InteractionKind.Click,
                local, screen, velocity, distance, duration, button);
            previousClickTime = time;
            previousClickScreen = screen;
        }
        Raise(InteractionKind.PointerUp, local, screen, velocity, distance, duration, button);
        IsPointerDown = false;
        IsDragging = false;
    }

    private void Raise(InteractionKind kind, Vector2 local, Vector2 screen, Vector2 velocity,
        float distance, double duration, PointerButton button)
        => Interaction?.Invoke(new InteractionEvent(kind, downRegion, local, screen, velocity, distance, duration, button));
}
