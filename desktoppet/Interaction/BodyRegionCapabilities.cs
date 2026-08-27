namespace DesktopPet.Interaction;

public static class BodyRegionCapabilities
{
    /// <summary>
    /// Only soft exposed-body regions participate in puppet liquify. Hair,
    /// clothes, accessories and shoes remain rigid and act as move handles.
    /// </summary>
    public static bool SupportsLocalPull(BodyRegion region)
        => region is BodyRegion.Face or BodyRegion.Arm or BodyRegion.Leg;
}
