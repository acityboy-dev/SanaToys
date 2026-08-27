using System.Numerics;

namespace DesktopPet.Physics;

/// <summary>
/// A stiff, bounded spring used by the local puppet deformation field.  It never
/// moves the native window; it only supplies an offset around the grabbed pixel.
/// </summary>
public sealed class LocalPullPhysics
{
    private const float Stiffness = 240f;
    private const float Damping = 30f;
    private const float MaxVelocity = 1800f;
    private Vector2 target;
    private Vector2 velocity;
    private float radius = 100;

    public Vector2 Offset { get; private set; }
    public bool IsDragging { get; private set; }

    public void Begin(float influenceRadius)
    {
        radius = MathF.Max(24, influenceRadius);
        target = Offset;
        IsDragging = true;
    }

    public void SetPointerDelta(Vector2 pointerDelta)
    {
        if (!IsDragging) return;
        var length = pointerDelta.Length();
        if (length < .001f)
        {
            target = Vector2.Zero;
            return;
        }

        // Rubber-like resistance: initially follows the cursor, then rapidly
        // gains tension.  The boundary of the deformation field stays pinned.
        var maximum = radius * .72f;
        var effective = maximum * (1 - MathF.Exp(-length / (radius * .62f)));
        target = pointerDelta / length * effective;
    }

    public void End()
    {
        IsDragging = false;
        target = Vector2.Zero;
        velocity *= .48f;
    }

    public void Cancel()
    {
        IsDragging = false;
        target = Vector2.Zero;
        Offset = Vector2.Zero;
        velocity = Vector2.Zero;
    }

    public void Step(float deltaSeconds)
    {
        if (deltaSeconds <= 0) return;
        var acceleration = (target - Offset) * Stiffness - velocity * Damping;
        velocity += acceleration * deltaSeconds;
        var speed = velocity.Length();
        if (speed > MaxVelocity) velocity *= MaxVelocity / speed;
        Offset += velocity * deltaSeconds;
        if (!IsDragging && Offset.LengthSquared() < .0025f && velocity.LengthSquared() < .01f)
        {
            Offset = Vector2.Zero;
            velocity = Vector2.Zero;
        }
    }
}
