using System.Numerics;
using DesktopPet.Configuration;

namespace DesktopPet.Physics;

public sealed class DragPhysics
{
    private readonly PhysicsConfig config;
    private Vector2 target;
    private float stretch;
    private float stretchVelocity;
    private float pressSquash;
    private float rotation;
    private float rotationVelocity;
    private Vector2 deformationAxis = Vector2.UnitX;

    public DragPhysics(PhysicsConfig config, Vector2 initialPosition)
    {
        this.config = config;
        Position = target = initialPosition;
    }

    public Vector2 Position { get; private set; }
    public Vector2 Velocity { get; private set; }
    public bool IsDragging { get; private set; }
    public float Stretch => stretch;
    public float PressSquash => pressSquash;
    public float RotationRadians => rotation;
    public Vector2 DeformationAxis => deformationAxis;
    public Vector2 SpringOffset => target - Position;

    public void BeginDrag(Vector2 desiredPosition)
    {
        IsDragging = true;
        target = desiredPosition;
        pressSquash = MathF.Max(pressSquash, .018f);
    }

    public void SetDragTarget(Vector2 desiredPosition) => target = desiredPosition;

    public void SettleAt(Vector2 desiredPosition) => target = desiredPosition;

    public void EndDrag()
    {
        IsDragging = false;
        stretchVelocity += Math.Clamp(Velocity.Length() / 9000f, 0, .28f);
        pressSquash = MathF.Max(pressSquash, .012f);
    }

    public void Teleport(Vector2 position)
    {
        Position = target = position;
        Velocity = Vector2.Zero;
    }

    public void ApplyReaction(Vector2 velocityImpulse, float deformationImpulse)
    {
        Velocity += velocityImpulse;
        stretchVelocity += deformationImpulse;
        pressSquash = MathF.Max(pressSquash, deformationImpulse * .3f);
    }

    public void Step(float dt)
    {
        dt = Math.Clamp(dt, 0, 1f / 30f);
        var displacement = target - Position;
        var maxOffset = (float)Math.Max(1, config.MaxOffset);
        if (displacement.LengthSquared() > maxOffset * maxOffset)
        {
            displacement = Vector2.Normalize(displacement) * maxOffset;
            Position = target - displacement;
        }
        var acceleration = displacement * (float)(config.Stiffness / config.Mass)
            - Velocity * (float)(config.Damping / config.Mass);
        Velocity += acceleration * dt;

        var maxVelocity = (float)config.MaxVelocity;
        if (Velocity.LengthSquared() > maxVelocity * maxVelocity)
            Velocity = Vector2.Normalize(Velocity) * maxVelocity;

        Position += Velocity * dt;

        var speed = Velocity.Length();
        if (speed > 8)
        {
            var desiredAxis = Vector2.Normalize(Velocity);
            deformationAxis = Vector2.Normalize(Vector2.Lerp(deformationAxis, desiredAxis, 1 - MathF.Exp(-dt * 14)));
        }

        var desiredStretch = IsDragging
            ? Math.Clamp(speed * (float)config.StretchStrength, 0, (float)config.MaxStretch)
            : 0f;
        const float deformationFrequency = 17f;
        const float deformationDamping = 8.5f;
        stretchVelocity += ((desiredStretch - stretch) * deformationFrequency * deformationFrequency
            - stretchVelocity * deformationDamping) * dt;
        stretch += stretchVelocity * dt;
        stretch = Math.Clamp(stretch, -(float)config.MaxStretch * .55f, (float)config.MaxStretch);

        pressSquash *= MathF.Exp(-dt * (IsDragging ? 5.5f : 12f));

        var desiredRotation = Math.Clamp(Velocity.X / 18000f, -.075f, .075f);
        rotationVelocity += ((desiredRotation - rotation) * 120f - rotationVelocity * 15f) * dt;
        rotation += rotationVelocity * dt;

        if (!IsDragging && displacement.LengthSquared() < .03f && Velocity.LengthSquared() < .05f)
        {
            Position = target;
            Velocity = Vector2.Zero;
        }

        if (!float.IsFinite(Position.X) || !float.IsFinite(Position.Y) ||
            !float.IsFinite(Velocity.X) || !float.IsFinite(Velocity.Y) || !float.IsFinite(stretch))
        {
            Position = target = Vector2.Zero;
            Velocity = Vector2.Zero;
            stretch = stretchVelocity = pressSquash = rotation = rotationVelocity = 0;
            deformationAxis = Vector2.UnitX;
            IsDragging = false;
        }
    }
}
