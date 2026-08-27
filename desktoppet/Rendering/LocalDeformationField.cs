using System.Numerics;
using DesktopPet.Interaction;

namespace DesktopPet.Rendering;

public readonly record struct LocalDeformationState(
    Vector2 PivotPixels,
    Vector2 Axis,
    Vector2 RadiusPixels,
    float Stretch,
    float PressSquash,
    float RotationRadians)
{
    public bool IsActive => MathF.Abs(Stretch) > .00015f || MathF.Abs(PressSquash) > .00015f ||
        MathF.Abs(RotationRadians) > .00015f;
}

public static class LocalDeformationField
{
    public static LocalDeformationState Create(
        Vector2 pivotPixels,
        Vector2 axis,
        BodyRegion region,
        float contentWidth,
        float contentHeight,
        float stretch,
        float pressSquash,
        float rotationRadians,
        float radiusScale = 1)
    {
        axis = axis.LengthSquared() < .25f ? Vector2.UnitX : Vector2.Normalize(axis);
        var normalizedY = contentHeight <= 0 ? .5f : pivotPixels.Y / contentHeight;
        var radius = RadiusFor(region, normalizedY, contentWidth, contentHeight) * Math.Clamp(radiusScale, .55f, 1.6f);
        return new LocalDeformationState(pivotPixels, axis, radius, stretch, pressSquash, rotationRadians);
    }

    public static Vector2 Deform(Vector2 point, in LocalDeformationState state)
    {
        if (!state.IsActive) return point;
        var relative = point - state.PivotPixels;
        var radiusX = MathF.Max(1, state.RadiusPixels.X);
        var radiusY = MathF.Max(1, state.RadiusPixels.Y);
        var normalizedDistance = MathF.Sqrt(
            relative.X * relative.X / (radiusX * radiusX) +
            relative.Y * relative.Y / (radiusY * radiusY));
        if (normalizedDistance >= 1) return point;

        var t = 1 - normalizedDistance;
        var falloff = t * t * (3 - 2 * t);
        var axis = state.Axis;
        var perpendicular = new Vector2(-axis.Y, axis.X);
        var along = Vector2.Dot(relative, axis);
        var across = Vector2.Dot(relative, perpendicular);

        var stretch = state.Stretch * falloff;
        var press = state.PressSquash * falloff;
        var deformed = state.PivotPixels
            + axis * (along * (1 + stretch - press * .72f))
            + perpendicular * (across * (1 - stretch * .52f + press * .36f));

        var localRotation = state.RotationRadians * falloff;
        if (MathF.Abs(localRotation) > .00001f)
        {
            var fromPivot = deformed - state.PivotPixels;
            var cosine = MathF.Cos(localRotation);
            var sine = MathF.Sin(localRotation);
            deformed = state.PivotPixels + new Vector2(
                fromPivot.X * cosine - fromPivot.Y * sine,
                fromPivot.X * sine + fromPivot.Y * cosine);
        }
        return deformed;
    }

    public static Vector2 Inverse(Vector2 deformedPoint, in LocalDeformationState state)
    {
        if (!state.IsActive) return deformedPoint;
        var estimate = deformedPoint;
        for (var i = 0; i < 5; i++) estimate += deformedPoint - Deform(estimate, state);
        return estimate;
    }

    public static Vector2 RadiusFor(BodyRegion region, float normalizedY, float contentWidth, float contentHeight)
    {
        var factors = region switch
        {
            BodyRegion.Head or BodyRegion.Face => new Vector2(.27f, .18f),
            BodyRegion.Hair => new Vector2(.34f, .27f),
            BodyRegion.Torso or BodyRegion.Arm => new Vector2(.29f, .21f),
            BodyRegion.Skirt => new Vector2(.30f, .18f),
            BodyRegion.Leg => new Vector2(.19f, .23f),
            BodyRegion.Foot => new Vector2(.17f, .14f),
            _ when normalizedY < .43f => new Vector2(.28f, .19f),
            _ when normalizedY < .72f => new Vector2(.29f, .22f),
            _ => new Vector2(.20f, .23f)
        };
        return new Vector2(
            MathF.Max(28, contentWidth * factors.X),
            MathF.Max(36, contentHeight * factors.Y));
    }
}
