namespace DesktopPet.Interaction;

public static class BodyRegionClassifier
{
    public static BodyRegion Classify(float normalizedX, float normalizedY)
    {
        if (normalizedX is < 0 or >= 1 || normalizedY is < 0 or >= 1) return BodyRegion.None;
        if (InsideEllipse(normalizedX, normalizedY, .283f, .286f, .039f, .016f) ||
            InsideEllipse(normalizedX, normalizedY, .400f, .239f, .044f, .018f))
            return BodyRegion.Cheek;
        if (InsideEllipse(normalizedX, normalizedY, .455f, .392f, .135f, .105f) ||
            InsideEllipse(normalizedX, normalizedY, .585f, .402f, .135f, .105f))
            return BodyRegion.Chest;
        if (normalizedY < .39f)
        {
            var faceX = (normalizedX - .37f) / .29f;
            var faceY = (normalizedY - .21f) / .17f;
            return faceX * faceX + faceY * faceY <= 1 ? BodyRegion.Face : BodyRegion.Hair;
        }
        if (normalizedY < .53f)
            return normalizedX is < .18f or > .82f ? BodyRegion.Arm : BodyRegion.Torso;
        if (normalizedY < .68f) return BodyRegion.Skirt;
        if (normalizedY < .91f) return BodyRegion.Leg;
        return BodyRegion.Foot;
    }

    private static bool InsideEllipse(float x, float y, float centerX, float centerY, float radiusX, float radiusY)
    {
        var nx = (x - centerX) / radiusX;
        var ny = (y - centerY) / radiusY;
        return nx * nx + ny * ny <= 1;
    }
}
