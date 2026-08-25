namespace US88.Core.Capture;

/// <summary>
/// One captured frame, exposed as a borrowed BGRA32 buffer.
///
/// The buffer belongs to the source and is REUSED on the next capture. Consumers
/// must finish with it (or copy it) before calling <see cref="IScreenSource.TryCapture"/>
/// again. This is the whole point: no per-frame allocation, so a long-running
/// mirror does not feed the garbage collector.
/// </summary>
public readonly struct CapturedFrame(byte[] buffer, int width, int height, int stride, bool isNew)
{
    public byte[] Buffer { get; } = buffer;
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int Stride { get; } = stride;

    /// <summary>
    /// False when the desktop had not changed since the previous capture, so the
    /// buffer still holds the previous image. Lets the caller skip re-encoding and
    /// re-sending an identical frame.
    /// </summary>
    public bool IsNew { get; } = isNew;

    public bool IsValid => Buffer is not null && Width > 0 && Height > 0;
}

/// <summary>
/// A source of desktop pixels for one region.
///
/// Two implementations exist on purpose:
///   <see cref="GdiScreenSource"/>  -- works everywhere, including displays whose
///       driver does not support Desktop Duplication.
///   <see cref="DxgiScreenSource"/> -- Desktop Duplication, GPU path, and reports
///       whether the frame actually changed.
///
/// The app prefers DXGI and falls back to GDI, because a virtual display driver
/// refusing duplication is a real possibility and must not break the app.
/// </summary>
public interface IScreenSource : IDisposable
{
    /// <summary>Monitor being captured.</summary>
    MonitorInfo Monitor { get; }

    /// <summary>Region in desktop coordinates that this source captures.</summary>
    CaptureRegion Region { get; }

    /// <summary>Short name for logs and the status UI.</summary>
    string Method { get; }

    /// <summary>
    /// Composite the mouse cursor into captured frames. Neither backend includes it on
    /// its own -- BitBlt and Desktop Duplication both leave the pointer out -- so each
    /// source draws it after the fact.
    /// </summary>
    bool DrawCursor { get; set; }

    /// <summary>
    /// Capture the region. Returns false when no frame is available within the
    /// timeout, which for Desktop Duplication simply means nothing moved.
    /// </summary>
    bool TryCapture(int timeoutMs, out CapturedFrame frame);

    /// <summary>
    /// Point the source at a different region without recreating it. The app calls
    /// this when the user edits the coordinates while mirroring is running.
    /// </summary>
    void SetRegion(CaptureRegion region);
}
