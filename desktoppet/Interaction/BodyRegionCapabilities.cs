namespace DesktopPet.Interaction;

public static class BodyRegionCapabilities
{
    /// <summary>
    /// Only the explicitly painted soft regions participate in puppet liquify.
    /// Everything else remains rigid and acts as a move handle.
    /// </summary>
    public static bool SupportsLocalPull(BodyRegion region)
        => region is BodyRegion.Cheek or BodyRegion.Chest or BodyRegion.Leg;
}
