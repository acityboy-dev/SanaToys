namespace US88.Core.Capture;

/// <summary>Which capture backend to use.</summary>
public enum CaptureBackend
{
    /// <summary>Try Desktop Duplication, fall back to GDI if it is unavailable.</summary>
    Auto,
    /// <summary>Force Desktop Duplication. Fails loudly if the output refuses.</summary>
    Dxgi,
    /// <summary>Force GDI BitBlt.</summary>
    Gdi,
}

/// <summary>
/// Creates a capture source, preferring Desktop Duplication but never depending on it.
///
/// Duplication is the faster path by a wide margin, but it is not always available and
/// the failure is a normal condition rather than a bug: a virtual display driver may
/// not implement it, another process may already be duplicating the output, and it can
/// be refused outright. Falling back keeps the app working on those machines instead of
/// presenting the user with an error they cannot act on.
/// </summary>
public static class ScreenSourceFactory
{
    /// <summary>
    /// Build a source for the region. <paramref name="note"/> explains what happened,
    /// including why a fallback was taken, so the app can log it once.
    /// </summary>
    public static IScreenSource Create(MonitorInfo monitor, CaptureRegion region,
                                       CaptureBackend backend, out string note)
    {
        if (backend == CaptureBackend.Gdi)
        {
            note = "GDI BitBlt (설정에서 선택됨)";
            return new GdiScreenSource(monitor, region);
        }

        try
        {
            var dxgi = new DxgiScreenSource(monitor, region);
            note = "DXGI Desktop Duplication";
            return dxgi;
        }
        catch (Exception ex)
        {
            if (backend == CaptureBackend.Dxgi) throw;
            note = $"GDI BitBlt 로 전환 — DXGI 사용 불가: {ex.Message}";
            return new GdiScreenSource(monitor, region);
        }
    }
}
