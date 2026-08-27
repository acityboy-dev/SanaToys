namespace DesktopPet.Interaction;

public static class BodyRegionClassifier
{
    public static BodyRegion Classify(float normalizedX, float normalizedY)
    {
        if (normalizedX is < 0 or >= 1 || normalizedY is < 0 or >= 1) return BodyRegion.None;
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
}
