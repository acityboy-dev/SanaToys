namespace US88.Core;

/// <summary>
/// How content is oriented on the panel.
///
/// Both halves of rotation are needed, and this was settled by experiment:
///
///   Screen content -> rotated by US, on the host.
///   Firmware UI (the offline clock) -> rotated by the DEVICE, via 0x0D Rotate.
///
/// We sent Rotate(1) = 90 degrees and then pushed an unrotated 480x1920 test
/// pattern. The pattern came out unchanged on the panel: red band still at the
/// top. So the device's rotation setting does NOT apply to pushed images -- it
/// only orients what the firmware itself draws, which is why the vendor
/// software's clock layout followed the orientation setting.
///
/// Consequence for the app: the two are set separately. We rotate the frames we
/// render to suit the capture region's shape, and we send 0x0D to match how the panel
/// is physically mounted so the offline clock is upright when the host is off. The
/// device's 90-degree bit leaves our pixels alone; its 180 bit does not, and
/// <see cref="RotationPlan"/> accounts for that.
/// </summary>
public enum PanelRotation
{
    /// <summary>Native portrait: 480 wide x 1920 tall.</summary>
    None = 0,
    /// <summary>Content is landscape, rotated 90 degrees clockwise onto the panel.</summary>
    Cw90 = 90,
    /// <summary>Portrait, upside down.</summary>
    Deg180 = 180,
    /// <summary>Content is landscape, rotated 90 degrees counter-clockwise.</summary>
    Ccw270 = 270,
}

public static class PanelRotationExtensions
{
    /// <summary>
    /// Logical canvas size for a rotation. At 90/270 the drawing surface is
    /// landscape (1920x480) and gets rotated into the panel's portrait frame.
    /// </summary>
    public static (int Width, int Height) CanvasSize(this PanelRotation rotation) =>
        rotation is PanelRotation.Cw90 or PanelRotation.Ccw270
            ? (Us88Protocol.PanelHeight, Us88Protocol.PanelWidth)
            : (Us88Protocol.PanelWidth, Us88Protocol.PanelHeight);
}

/// <summary>
/// How one user-facing orientation is split between the host and the device.
///
/// The device's rotation parameter (0x0D) is a BIT FIELD, not an angle:
///
///     bit 0 (value &amp; 1) = rotate 90
///     bit 1 (value &amp; 2) = flip 180
///
/// which is exactly why the vendor UI exposes it as two toggles, "flip" and
/// "rotate 90", and builds 180/270 by combining them.
///
/// The two bits do not act on the same things:
///
///     pushed images : ONLY the 180 flip applies. The 90 bit does nothing to them,
///                     which makes sense -- rotating a 480x1920 image by 90 gives
///                     1920x480 and no longer fits the panel.
///     firmware UI   : the full rotation applies, because the firmware lays out its
///                     own content (the offline clock) for the orientation.
///
/// Evidence: with device = 2 or 3 a pushed frame comes out flipped and 2 and 3 look
/// identical; with device = 0 or 1 it comes out unflipped and 0 and 1 look identical.
/// Meanwhile the offline clock after a power cycle was portrait at device 0 and
/// rotated at device 1. See docs/US88_PROTOCOL.md 2.13.
///
/// So to honour a single orientation the host must rotate by whatever the device
/// will not do, and the device value must still carry the full angle so the clock
/// is right:
///
///     0   -> device 0, host 0
///     90  -> device 1, host 90
///     180 -> device 2, host 0      (the device supplies the 180)
///     270 -> device 3, host 90     (90 from us + 180 from the device)
/// </summary>
public readonly record struct RotationPlan(PanelRotation HostRotation, byte DeviceValue)
{
    /// <summary>
    /// Split one orientation that governs both the image and the clock.
    /// Equivalent to <see cref="For(PanelRotation, PanelRotation)"/> with the same
    /// value for each.
    /// </summary>
    public static RotationPlan For(PanelRotation orientation) => For(orientation, orientation);

    /// <summary>
    /// Split into host and device parts when the image and the firmware clock are
    /// oriented independently.
    ///
    /// They need to be separable because they answer different questions. The clock's
    /// orientation follows how the panel is physically mounted, and it is all the
    /// firmware has to go on when the host is off. The image's orientation follows how
    /// the captured source maps onto the panel, which changes with the capture region:
    /// a landscape region needs a quarter turn, a source already shaped 480x1920 needs
    /// none. Tying them together forced a wrong clock whenever the source shape changed.
    ///
    /// They are not fully independent, though. The device value is a bit field and its
    /// 180 bit acts on pushed images as well as on the firmware UI, so whatever the
    /// mounting contributes has to come back out of the host rotation.
    /// </summary>
    /// <param name="image">Desired orientation of the mirrored image on the panel.</param>
    /// <param name="clock">Panel mounting, which the firmware clock follows.</param>
    public static RotationPlan For(PanelRotation image, PanelRotation clock)
    {
        int quarters = ((int)clock / 90) & 0x03;
        byte deviceValue = (byte)quarters;

        // The device contributes 180 when bit 1 is set; we supply the remainder.
        int deviceDegrees = (quarters & 0x02) != 0 ? 180 : 0;
        int hostDegrees = (((int)image - deviceDegrees) % 360 + 360) % 360;
        return new RotationPlan((PanelRotation)hostDegrees, deviceValue);
    }

    public override string ToString() =>
        $"host {(int)HostRotation}deg + device 0x{DeviceValue:X2}";
}
