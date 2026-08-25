using System.Diagnostics;
using System.Runtime.InteropServices;

namespace US88.Core.Capture;

/// <summary>
/// Screen capture via DXGI Desktop Duplication.
///
/// Why this exists: the GDI path measured 15-16 ms per capture of an 800x600 region,
/// which alone put a ceiling near 30 fps on the whole pipeline. Duplication hands us
/// the desktop image the compositor already has, and the only copy is a GPU-side
/// CopySubresourceRegion of just the region we want, followed by one staging read.
///
/// It also reports whether the desktop actually changed: on a still screen
/// AcquireNextFrame times out, and this returns the previous buffer with
/// <see cref="CapturedFrame.IsNew"/> false, so the caller can throttle instead of
/// re-encoding an identical image.
///
/// It is NOT a drop-in replacement for every case, which is why GdiScreenSource is
/// kept: duplication can be refused by a driver (some virtual displays), can be lost
/// on a mode change or session switch (handled here by rebuilding), and only one
/// process can duplicate a given output at a time.
///
/// The COM plumbing is done with vtable function pointers rather than declared
/// interfaces. ID3D11DeviceContext has 40-odd methods before the two we need, and
/// declaring them all just to reach CopySubresourceRegion is a large surface for a
/// small gain. Every slot index below is from d3d11.h / dxgi1_2.h and is commented.
/// </summary>
public sealed unsafe class DxgiScreenSource : IScreenSource
{
    private IntPtr _device;
    private IntPtr _context;
    private IntPtr _duplication;
    private IntPtr _staging;
    private IntPtr _output1;

    private byte[] _buffer = [];
    private int _bufW, _bufH;
    private bool _hasFrame;

    // Duplication never includes the pointer, so when the cursor is wanted it is
    // composited into a second buffer. It has to be a second one: drawing into
    // _buffer would leave a trail, because a still desktop is not re-copied and the
    // previously drawn cursor would survive into the next frame.
    private byte[] _composite = [];
    private readonly CursorOverlay _cursor = new();

    // The duplicated texture is always in the display's UNROTATED orientation. When
    // Windows shows a display rotated, GDI reports the rotated size but DXGI does not,
    // and the rotation arrives separately in DXGI_OUTPUT_DESC.Rotation. Ignoring it
    // produced a box outside the texture; CopySubresourceRegion then silently did
    // nothing and every frame came out black.
    private uint _outputRotation = DXGI_MODE_ROTATION_IDENTITY;
    private int _texW, _texH;      // texture space, unrotated
    private int _stageW, _stageH;  // staging texture size, texture space

    /// <summary>
    /// Pixel format of the duplicated desktop. Checked because the staging texture is
    /// BGRA8 and a cross-format CopySubresourceRegion is a silent no-op.
    /// </summary>
    private uint _srcFormat = DXGI_FORMAT_B8G8R8A8_UNORM;

    // Which part of the staging texture the last copy actually filled. Anything
    // outside it is stale and must be read as black.
    private int _coverX, _coverY, _coverW, _coverH;
    private bool _fullyCovered = true;

    private D3D11_BOX _lastBox;
    private uint _lastAccumulated;
    private uint _lastPitch;

    // Frame metadata that was being read into the struct and then ignored.
    //
    // ProtectedContentMaskedOut is the one that matters for a rectangle of the frame
    // coming out wrong: when the desktop contains protected or overlay-composited
    // content, duplication blanks or omits that window's rectangle instead of failing,
    // so the capture succeeds and the pixels are simply not the ones on screen.
    private int _lastProtected;
    private int _lastRectsCoalesced;
    private uint _lastMetadataBytes;

    // Losing duplication is an ordinary event, not a failure: every UAC prompt, lock
    // screen, Ctrl+Alt+Del and resolution change takes it away, and nothing in this
    // process can duplicate the output until the secure desktop goes again. So the
    // handle is dropped and retried on a timer instead of being rebuilt inline -- the
    // inline rebuild ran while the secure desktop was still up, threw, and left this
    // source permanently dead with no way back short of restarting the app.
    private readonly Stopwatch _rebuildClock = Stopwatch.StartNew();
    private long _lastRebuildMs = -RebuildIntervalMs;
    private long _lostAtMs = -1;
    private int _lastRebuildHr;

    /// <summary>How often to retry duplication while it is refused.</summary>
    private const int RebuildIntervalMs = 250;

    public MonitorInfo Monitor { get; }
    public CaptureRegion Region { get; private set; }
    public string Method => "DXGI Desktop Duplication";

    /// <summary>
    /// Composite the mouse cursor into captured frames. Off by default, matching the
    /// duplication API, which reports the pointer separately and never draws it.
    /// </summary>
    public bool DrawCursor { get; set; }

    /// <summary>Frames where AcquireNextFrame reported nothing new.</summary>
    public long TimeoutCount { get; private set; }

    /// <summary>Frames that carried only a pointer update, with no desktop image.</summary>
    public long PointerOnlyCount { get; private set; }

    /// <summary>
    /// What the last capture actually did: output rotation, texture size, the box that
    /// was copied, what the frame info said, and how much of the result was non-black.
    ///
    /// A duplication that "works" but yields black is indistinguishable from a broken
    /// one without these numbers, and guessing at it wasted a lot of time.
    /// </summary>
    public string LastDiagnostics { get; private set; } = "(아직 캡처 없음)";

    /// <summary>
    /// True while duplication is missing and being retried. Captures return false for
    /// the duration; the source is not broken and needs nothing done to it.
    /// </summary>
    public bool IsUnavailable => _duplication == IntPtr.Zero;

    /// <summary>
    /// How long duplication has been missing, or zero when it is working.
    ///
    /// The app watches this to tell the two cases apart: a second or two is an ordinary
    /// UAC prompt and recovers on its own, while a refusal that stands for a minute is
    /// structural and means it should switch to GDI.
    /// </summary>
    public TimeSpan UnavailableFor =>
        _lostAtMs < 0 ? TimeSpan.Zero
                      : TimeSpan.FromMilliseconds(_rebuildClock.ElapsedMilliseconds - _lostAtMs);

    /// <summary>Why the last retry failed, for the log. Null while duplication works.</summary>
    public string? UnavailableReason => _lastRebuildHr == 0 ? null : DescribeHr(_lastRebuildHr);

    /// <summary>
    /// Whether duplication reported that protected or overlay-composited content was
    /// masked out of the last frame.
    ///
    /// Worth surfacing because such a frame captures successfully and looks valid: a
    /// window-shaped rectangle of it is simply not what is on screen. Duplication does
    /// not fail for this, so without checking the flag there is nothing to distinguish
    /// it from a good capture.
    /// </summary>
    public bool LastFrameHadMaskedContent => _lastProtected != 0;

    /// <summary>How many frames so far reported masked-out content.</summary>
    public long MaskedContentFrames { get; private set; }

    public DxgiScreenSource(MonitorInfo monitor, CaptureRegion region)
    {
        Monitor = monitor;
        Region = region;
        Initialize();
        SetRegion(region);
    }

    // ------------------------------------------------------------------ lifecycle

    private void Initialize()
    {
        // Null adapter + hardware driver: let Windows pick the adapter that owns the
        // desktop. BGRA support is required for the format the desktop uses.
        int hr = D3D11CreateDevice(IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero,
                                   D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                                   IntPtr.Zero, 0, D3D11_SDK_VERSION,
                                   out _device, out _, out _context);
        Check(hr, "D3D11CreateDevice");

        var dxgiDevice = QueryInterface(_device, IID_IDXGIDevice);
        try
        {
            // IDXGIDevice::GetAdapter is slot 7 (IUnknown 0-2, IDXGIObject 3-6).
            IntPtr adapter;
            hr = ((delegate* unmanaged<IntPtr, out IntPtr, int>)Vtbl(dxgiDevice, 7))(
                dxgiDevice, out adapter);
            Check(hr, "IDXGIDevice::GetAdapter");

            try
            {
                _output1 = FindOutput(adapter, Monitor.DeviceName);
            }
            finally
            {
                Release(adapter);
            }
        }
        finally
        {
            Release(dxgiDevice);
        }

        CreateDuplication();
    }

    /// <summary>Find the adapter output whose GDI device name matches, as IDXGIOutput1.</summary>
    private IntPtr FindOutput(IntPtr adapter, string deviceName)
    {
        for (uint i = 0; ; i++)
        {
            // IDXGIAdapter::EnumOutputs is slot 7.
            IntPtr output;
            int hr = ((delegate* unmanaged<IntPtr, uint, out IntPtr, int>)Vtbl(adapter, 7))(
                adapter, i, out output);
            if (hr != 0) break;

            try
            {
                // IDXGIOutput::GetDesc is slot 7.
                DXGI_OUTPUT_DESC desc;
                hr = ((delegate* unmanaged<IntPtr, DXGI_OUTPUT_DESC*, int>)Vtbl(output, 7))(
                    output, &desc);
                if (hr == 0)
                {
                    var name = new string(desc.DeviceName).TrimEnd(' ');
                    if (string.Equals(name, deviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        _outputRotation = desc.Rotation;
                        // DesktopCoordinates is the ROTATED rectangle; the texture is
                        // unrotated, so the axes swap for the quarter turns.
                        int dw = desc.right - desc.left;
                        int dh = desc.bottom - desc.top;
                        bool quarter = desc.Rotation == DXGI_MODE_ROTATION_ROTATE90 ||
                                       desc.Rotation == DXGI_MODE_ROTATION_ROTATE270;
                        _texW = quarter ? dh : dw;
                        _texH = quarter ? dw : dh;
                        return QueryInterface(output, IID_IDXGIOutput1);
                    }
                }
            }
            finally
            {
                Release(output);
            }
        }
        throw new NotSupportedException(
            $"DXGI 출력에서 {deviceName} 을 찾지 못했습니다. 이 화면은 Desktop Duplication 을 " +
            "제공하지 않을 수 있습니다.");
    }

    /// <summary>
    /// Construction path: get duplication or explain why not, so the factory can fall
    /// back to GDI and the app can log a reason the user can act on.
    /// </summary>
    private void CreateDuplication()
    {
        int hr = TryCreateDuplication();
        if (hr < 0) throw new NotSupportedException(DescribeHr(hr));
    }

    /// <summary>
    /// Ask for a duplication object and return the HRESULT rather than throwing.
    ///
    /// The runtime retry path needs this. Duplication is refused for reasons that are
    /// mostly temporary, and an exception there would escape the capture call into the
    /// mirror loop, which treats exceptions as device failures.
    /// </summary>
    private int TryCreateDuplication()
    {
        if (_duplication != IntPtr.Zero) { Release(_duplication); _duplication = IntPtr.Zero; }

        // IDXGIOutput1::DuplicateOutput is slot 22 (IDXGIOutput ends at 21).
        IntPtr dup;
        int hr = ((delegate* unmanaged<IntPtr, IntPtr, out IntPtr, int>)Vtbl(_output1, 22))(
            _output1, _device, out dup);
        if (hr < 0) return hr;
        _duplication = dup;

        // Pick up the geometry of the duplication we just got, rather than trusting what
        // the last one had. A resolution or rotation change is one of the things that
        // invalidates duplication in the first place, so by the time we rebuild, the
        // numbers have usually already moved.
        bool changed = RefreshDuplicationDesc();

        if (_srcFormat != DXGI_FORMAT_B8G8R8A8_UNORM && _srcFormat != DXGI_FORMAT_B8G8R8X8_UNORM)
        {
            // CopySubresourceRegion between different formats does nothing and reports
            // nothing, leaving the staging texture holding whatever it held before. Fail
            // instead, so the app falls back to GDI rather than sending stale memory to
            // the panel.
            Release(_duplication);
            _duplication = IntPtr.Zero;
            return DXGI_ERROR_UNSUPPORTED;
        }

        if (changed && _bufW > 0)
        {
            // A quarter turn swaps the staging texture's axes, so it has to be rebuilt
            // even though the region did not change.
            RebuildStaging();
            _hasFrame = false;
        }
        return hr;
    }

    /// <summary>
    /// Re-read the duplicated desktop's size, rotation and pixel format.
    ///
    /// Returns whether the geometry moved. These were previously read once, in the
    /// constructor, and never again. After a mode change the stale values made
    /// <see cref="TextureBox"/> clip the copy against the OLD dimensions while
    /// <c>_fullyCovered</c> still claimed the whole staging texture had been written --
    /// so CopyOut read rows the copy had never touched. That is uninitialized video
    /// memory, and it arrived as bands of orange and white in the middle of the frame,
    /// which then went to the panel.
    ///
    /// IDXGIOutputDuplication::GetDesc is used rather than IDXGIOutput::GetDesc because
    /// it describes the desktop image we are actually copying from: ModeDesc is the
    /// unrotated surface, which is exactly what the copy box is expressed in.
    /// </summary>
    private bool RefreshDuplicationDesc()
    {
        // IDXGIOutputDuplication::GetDesc is slot 7 (IUnknown 0-2, IDXGIObject 3-6).
        // It returns void, so there is no HRESULT to check.
        DXGI_OUTDUPL_DESC desc;
        ((delegate* unmanaged<IntPtr, DXGI_OUTDUPL_DESC*, void>)Vtbl(_duplication, 7))(
            _duplication, &desc);

        // ModeDesc reports the size as PRESENTED, the same as DesktopCoordinates -- a
        // 1440x2560 portrait display rotated 90 degrees reports 1440x2560 here, not the
        // 2560x1440 surface the copy box is addressed in. So the axes swap for the
        // quarter turns, exactly as they did when this came from IDXGIOutput::GetDesc.
        //
        // Taking ModeDesc at face value is not a theoretical mistake: it put the copy
        // box outside the texture on both rotated displays on this machine, which the
        // verification console caught as full=False on a full-monitor region.
        bool quarter = desc.Rotation == DXGI_MODE_ROTATION_ROTATE90 ||
                       desc.Rotation == DXGI_MODE_ROTATION_ROTATE270;
        int tw = quarter ? (int)desc.ModeHeight : (int)desc.ModeWidth;
        int th = quarter ? (int)desc.ModeWidth : (int)desc.ModeHeight;
        bool changed = tw != _texW || th != _texH || desc.Rotation != _outputRotation;

        _texW = tw;
        _texH = th;
        _outputRotation = desc.Rotation;
        _srcFormat = desc.Format;
        return changed;
    }

    /// <summary>
    /// Size the staging texture for the current region and rotation.
    ///
    /// Split out of <see cref="SetRegion"/> because a rotation change needs it without
    /// the region having changed, and SetRegion returns early in that case.
    /// </summary>
    private void RebuildStaging()
    {
        bool quarter = _outputRotation == DXGI_MODE_ROTATION_ROTATE90 ||
                       _outputRotation == DXGI_MODE_ROTATION_ROTATE270;
        CreateStaging(quarter ? _bufH : _bufW, quarter ? _bufW : _bufH);
    }

    /// <summary>
    /// Retry duplication, at most once per <see cref="RebuildIntervalMs"/> so that a
    /// standing refusal costs one call every quarter second instead of one per frame.
    /// </summary>
    private bool TryRebuildDuplication()
    {
        long now = _rebuildClock.ElapsedMilliseconds;
        if (now - _lastRebuildMs < RebuildIntervalMs) return false;
        _lastRebuildMs = now;

        int hr = TryCreateDuplication();
        if (hr >= 0)
        {
            _lostAtMs = -1;
            _lastRebuildHr = 0;
            return true;
        }

        _lastRebuildHr = hr;
        if (_lostAtMs < 0) _lostAtMs = now;
        return false;
    }

    /// <summary>Note that duplication is gone, and start the clock on how long.</summary>
    private void DropDuplication()
    {
        if (_duplication != IntPtr.Zero) { Release(_duplication); _duplication = IntPtr.Zero; }
        if (_lostAtMs < 0) _lostAtMs = _rebuildClock.ElapsedMilliseconds;
    }

    /// <summary>Either spelling of "denied" that the duplication API can return.</summary>
    private static bool IsAccessDenied(int hr) =>
        hr == E_ACCESSDENIED || hr == DXGI_ERROR_ACCESS_DENIED;

    /// <summary>
    /// Refusals that resolve themselves and must be retried rather than reported as a
    /// broken capture.
    /// </summary>
    private static bool IsTransient(int hr) =>
        IsAccessDenied(hr) || hr == DXGI_ERROR_ACCESS_LOST ||
        hr == DXGI_ERROR_NOT_CURRENTLY_AVAILABLE || hr == DXGI_ERROR_SESSION_DISCONNECTED;

    private static string DescribeHr(int hr) => hr switch
    {
        E_ACCESSDENIED or DXGI_ERROR_ACCESS_DENIED =>
            "Desktop Duplication 접근이 거부되었습니다 " +
            "(보안 데스크톱: UAC 프롬프트 · 잠금 화면 · Ctrl+Alt+Del)",
        DXGI_ERROR_NOT_CURRENTLY_AVAILABLE =>
            "이 출력은 이미 다른 프로그램이 복제 중이거나 복제를 허용하지 않습니다",
        DXGI_ERROR_SESSION_DISCONNECTED => "세션이 분리되었습니다",
        DXGI_ERROR_ACCESS_LOST => "복제 연결이 끊어졌습니다",
        DXGI_ERROR_UNSUPPORTED =>
            "이 화면의 픽셀 형식을 지원하지 않습니다 (BGRA8 아님 — HDR 또는 10비트 색). " +
            "GDI 캡처를 사용하세요",
        _ => $"DuplicateOutput 실패 (HRESULT 0x{hr:X8})",
    };

    public void SetRegion(CaptureRegion region)
    {
        if (region.IsEmpty) throw new ArgumentException("empty region", nameof(region));
        Region = region;
        if (region.Width == _bufW && region.Height == _bufH) return;

        _bufW = region.Width;
        _bufH = region.Height;
        _buffer = new byte[_bufW * _bufH * 4];
        _composite = new byte[_buffer.Length];
        _hasFrame = false;

        // A quarter turn swaps the axes between desktop space and texture space, so the
        // staging texture that receives the copy is sized in texture space.
        RebuildStaging();
    }

    /// <summary>
    /// Map the capture region from desktop coordinates into the unrotated texture.
    /// Returns the box to copy, in texture space.
    /// </summary>
    private D3D11_BOX TextureBox()
    {
        // Region relative to this output's top-left, in rotated (desktop) space.
        int x = Region.X - Monitor.X;
        int y = Region.Y - Monitor.Y;
        int w = Region.Width;
        int h = Region.Height;

        int left, top, right, bottom;
        switch (_outputRotation)
        {
            case DXGI_MODE_ROTATION_ROTATE90:
                left = y;
                top = _texH - (x + w);
                right = y + h;
                bottom = _texH - x;
                break;
            case DXGI_MODE_ROTATION_ROTATE180:
                left = _texW - (x + w);
                top = _texH - (y + h);
                right = _texW - x;
                bottom = _texH - y;
                break;
            case DXGI_MODE_ROTATION_ROTATE270:
                left = _texW - (y + h);
                top = x;
                right = _texW - y;
                bottom = x + w;
                break;
            default:
                left = x; top = y; right = x + w; bottom = y + h;
                break;
        }

        // Intersect with the texture rather than clamping it. Clamping moved the box
        // back inside, so a region dragged off the edge kept showing the same pixels
        // with a black band where the missing part should have been -- the image never
        // appeared to move. Taking the intersection and copying it to the matching
        // offset makes the picture slide the way GDI's BitBlt does, with the part that
        // lies outside the display simply black.
        int ileft = Math.Max(left, 0);
        int itop = Math.Max(top, 0);
        int iright = Math.Min(right, _texW);
        int ibottom = Math.Min(bottom, _texH);

        _coverX = ileft - left;          // where the copy lands in the staging texture
        _coverY = itop - top;
        _coverW = Math.Max(0, iright - ileft);
        _coverH = Math.Max(0, ibottom - itop);
        _fullyCovered = _coverX == 0 && _coverY == 0 &&
                        _coverW == _stageW && _coverH == _stageH;

        if (_coverW == 0 || _coverH == 0)
            return default;              // nothing of the region is on this display

        return new D3D11_BOX
        {
            left = (uint)ileft, top = (uint)itop, front = 0,
            right = (uint)iright, bottom = (uint)ibottom, back = 1,
        };
    }

    private void CreateStaging(int w, int h)
    {
        if (_staging != IntPtr.Zero) { Release(_staging); _staging = IntPtr.Zero; }

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDescCount = 1,
            SampleDescQuality = 0,
            Usage = D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = D3D11_CPU_ACCESS_READ,
            MiscFlags = 0,
        };

        // ID3D11Device::CreateTexture2D is slot 5 (IUnknown 0-2, CreateBuffer 3,
        // CreateTexture1D 4).
        IntPtr tex;
        int hr = ((delegate* unmanaged<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, out IntPtr, int>)
            Vtbl(_device, 5))(_device, &desc, IntPtr.Zero, out tex);
        Check(hr, "CreateTexture2D (staging)");

        _staging = tex;
        _stageW = w;
        _stageH = h;
    }

    // -------------------------------------------------------------------- capture

    public bool TryCapture(int timeoutMs, out CapturedFrame frame)
    {
        frame = default;
        if (_staging == IntPtr.Zero) return false;

        // Duplication may be gone because the secure desktop has it. Retry on the way
        // in: this used to be a bare "return false", so once the handle was lost the
        // source never captured again.
        if (_duplication == IntPtr.Zero && !TryRebuildDuplication()) return false;

        var info = new DXGI_OUTDUPL_FRAME_INFO();
        IntPtr resource;

        // IDXGIOutputDuplication::AcquireNextFrame is slot 8 (IDXGIObject 3-6, GetDesc 7).
        int hr = ((delegate* unmanaged<IntPtr, uint, DXGI_OUTDUPL_FRAME_INFO*, out IntPtr, int>)
            Vtbl(_duplication, 8))(_duplication, (uint)timeoutMs, &info, out resource);

        if (hr == DXGI_ERROR_WAIT_TIMEOUT)
        {
            // Nothing changed. Hand back the previous image so the caller still has a
            // frame to work with, flagged as not new.
            TimeoutCount++;
            if (!_hasFrame) return false;
            frame = new CapturedFrame(_buffer, _bufW, _bufH, _bufW * 4, isNew: false);
            return true;
        }

        if (IsTransient(hr))
        {
            // Mode change, resolution change, secure desktop, driver reset. The
            // duplication object is dead but the D3D device and staging texture are
            // fine, so drop just the handle and let the retry above pick it up.
            //
            // Rebuilding inline here was the defect: it ran while the secure desktop
            // was still up, DuplicateOutput returned access-denied, and the exception
            // escaped into the mirror loop's device-failure handler -- which tore down
            // the USB panel and left this source dead for good.
            DropDuplication();
            return false;
        }
        Check(hr, "AcquireNextFrame");

        // A frame with no accumulated updates carries only pointer movement: the
        // desktop image in it is not valid, and copying it yields zeros. That is
        // exactly what produced black frames -- the very first AcquireNextFrame on this
        // machine returns AccumulatedFrames = 0, and we were copying it anyway.
        //
        // Release it and report "nothing new", the same as a timeout. The next real
        // desktop update gives us an image.
        if (info.AccumulatedFrames == 0 && info.LastPresentTime == 0)
        {
            Release(resource);
            ((delegate* unmanaged<IntPtr, int>)Vtbl(_duplication, 14))(_duplication);
            PointerOnlyCount++;
            if (!_hasFrame) return false;
            if (DrawCursor)
            {
                // The pointer moved over an unchanged desktop. Report it as a new frame
                // so the panel follows the cursor instead of freezing it in place.
                frame = new CapturedFrame(WithCursor(), _bufW, _bufH, _bufW * 4, isNew: true);
                return true;
            }
            frame = new CapturedFrame(_buffer, _bufW, _bufH, _bufW * 4, isNew: false);
            return true;
        }

        try
        {
            var texture = QueryInterface(resource, IID_ID3D11Texture2D);
            try
            {
                // Copy only the region, on the GPU. The box is in the output's own
                // coordinates, so the monitor origin comes off the desktop coordinates.
                var box = TextureBox();
                _lastBox = box;
                _lastAccumulated = info.AccumulatedFrames;
                _lastProtected = info.ProtectedContentMaskedOut;
                _lastRectsCoalesced = info.RectsCoalesced;
                _lastMetadataBytes = info.TotalMetadataBufferSize;
                if (_lastProtected != 0) MaskedContentFrames++;

                if (_coverW > 0 && _coverH > 0)
                {
                    // ID3D11DeviceContext::CopySubresourceRegion is slot 46.
                    ((delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint,
                                          D3D11_BOX*, void>)Vtbl(_context, 46))(
                        _context, _staging, 0, (uint)_coverX, (uint)_coverY, 0, texture, 0, &box);
                }

                // ID3D11DeviceContext::Map is slot 14.
                var mapped = new D3D11_MAPPED_SUBRESOURCE();
                hr = ((delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint,
                                           D3D11_MAPPED_SUBRESOURCE*, int>)Vtbl(_context, 14))(
                    _context, _staging, 0, D3D11_MAP_READ, 0, &mapped);
                Check(hr, "Map(staging)");
                _lastPitch = mapped.RowPitch;

                try
                {
                    CopyOut(&mapped);
                }
                finally
                {
                    // ID3D11DeviceContext::Unmap is slot 15.
                    ((delegate* unmanaged<IntPtr, IntPtr, uint, void>)Vtbl(_context, 15))(
                        _context, _staging, 0);
                }
            }
            finally
            {
                Release(texture);
            }
        }
        finally
        {
            Release(resource);
            // IDXGIOutputDuplication::ReleaseFrame is slot 14. Must happen before the
            // next AcquireNextFrame or duplication stalls.
            ((delegate* unmanaged<IntPtr, int>)Vtbl(_duplication, 14))(_duplication);
        }

        // Count non-black pixels on a sparse grid: enough to tell "we got an image"
        // from "we got zeros", without scanning megabytes every frame.
        int nonBlack = 0, sampled = 0;
        for (int i = 0; i < _buffer.Length; i += 4 * 97)
        {
            sampled++;
            if (_buffer[i] != 0 || _buffer[i + 1] != 0 || _buffer[i + 2] != 0) nonBlack++;
        }
        LastDiagnostics =
            $"rotation={_outputRotation} fmt={_srcFormat} tex={_texW}x{_texH} " +
            $"stage={_stageW}x{_stageH} " +
            $"buf={_bufW}x{_bufH} box=({_lastBox.left},{_lastBox.top})-" +
            $"({_lastBox.right},{_lastBox.bottom}) accum={_lastAccumulated} " +
            $"pitch={_lastPitch} cover=({_coverX},{_coverY})+{_coverW}x{_coverH} " +
            $"full={_fullyCovered} nonblack={nonBlack}/{sampled} " +
            $"protected={_lastProtected} rects={_lastRectsCoalesced} meta={_lastMetadataBytes}";

        _hasFrame = true;
        frame = new CapturedFrame(DrawCursor ? WithCursor() : _buffer,
                                  _bufW, _bufH, _bufW * 4, isNew: true);
        return true;
    }

    /// <summary>
    /// Move the mapped staging pixels into the managed buffer, undoing the display
    /// rotation so the buffer is always in desktop orientation.
    ///
    /// Unrotated displays take the fast path of one memcpy per row. The quarter turns
    /// need a per-pixel walk, still far cheaper than the GDI read it replaces.
    /// </summary>
    private void CopyOut(D3D11_MAPPED_SUBRESOURCE* mapped)
    {
        var src = (byte*)mapped->pData;
        int pitch = (int)mapped->RowPitch;

        fixed (byte* dstBase = _buffer)
        {
            if (_coverW == 0 || _coverH == 0)
            {
                Array.Clear(_buffer);
                return;
            }

            if (_outputRotation == DXGI_MODE_ROTATION_IDENTITY)
            {
                int rowBytes = _bufW * 4;
                if (_fullyCovered)
                {
                    for (int y = 0; y < _bufH; y++)
                        Buffer.MemoryCopy(src + (long)y * pitch, dstBase + (long)y * rowBytes,
                                          rowBytes, rowBytes);
                    return;
                }

                // Partly off-display: black everywhere, then drop the covered block in
                // at its own offset so the visible part sits where it belongs.
                Array.Clear(_buffer);
                int copyBytes = _coverW * 4;
                for (int y = 0; y < _coverH; y++)
                {
                    Buffer.MemoryCopy(src + (long)(_coverY + y) * pitch + (long)_coverX * 4,
                                      dstBase + (long)(_coverY + y) * rowBytes + (long)_coverX * 4,
                                      copyBytes, copyBytes);
                }
                return;
            }

            for (int y = 0; y < _bufH; y++)
            {
                uint* dst = (uint*)(dstBase + (long)y * _bufW * 4);
                for (int x = 0; x < _bufW; x++)
                {
                    // Destination is desktop-oriented; find where that pixel sits in the
                    // unrotated staging copy.
                    int sx, sy;
                    if (_outputRotation == DXGI_MODE_ROTATION_ROTATE90)
                    {
                        sx = y;
                        sy = _stageH - 1 - x;
                    }
                    else if (_outputRotation == DXGI_MODE_ROTATION_ROTATE180)
                    {
                        sx = _stageW - 1 - x;
                        sy = _stageH - 1 - y;
                    }
                    else
                    {
                        sx = _stageW - 1 - y;
                        sy = x;
                    }

                    // Outside the copied block the staging texture holds stale pixels
                    // from an earlier frame, so those read as black.
                    dst[x] = (uint)(sx - _coverX) >= (uint)_coverW ||
                             (uint)(sy - _coverY) >= (uint)_coverH
                        ? 0xFF000000
                        : *(uint*)(src + (long)sy * pitch + (long)sx * 4);
                }
            }
        }
    }

    /// <summary>
    /// The captured frame with the cursor drawn on top, in a separate buffer so the
    /// clean copy survives for the next frame.
    /// </summary>
    private byte[] WithCursor()
    {
        Buffer.BlockCopy(_buffer, 0, _composite, 0, _buffer.Length);
        _cursor.Draw(_composite, _bufW, _bufH, Region.X, Region.Y);
        return _composite;
    }

    public void Dispose()
    {
        _cursor.Dispose();
        if (_duplication != IntPtr.Zero) { Release(_duplication); _duplication = IntPtr.Zero; }
        if (_staging != IntPtr.Zero) { Release(_staging); _staging = IntPtr.Zero; }
        if (_output1 != IntPtr.Zero) { Release(_output1); _output1 = IntPtr.Zero; }
        if (_context != IntPtr.Zero) { Release(_context); _context = IntPtr.Zero; }
        if (_device != IntPtr.Zero) { Release(_device); _device = IntPtr.Zero; }
    }

    // ----------------------------------------------------------------- COM helpers

    /// <summary>Address of vtable slot <paramref name="index"/> on a COM pointer.</summary>
    private static void* Vtbl(IntPtr obj, int index) =>
        (void*)(*(IntPtr*)(*(IntPtr*)obj + index * IntPtr.Size));

    private static IntPtr QueryInterface(IntPtr obj, Guid iid)
    {
        IntPtr result;
        int hr = ((delegate* unmanaged<IntPtr, Guid*, out IntPtr, int>)Vtbl(obj, 0))(
            obj, &iid, out result);
        Check(hr, "QueryInterface");
        return result;
    }

    private static void Release(IntPtr obj)
    {
        if (obj != IntPtr.Zero)
            ((delegate* unmanaged<IntPtr, uint>)Vtbl(obj, 2))(obj);
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"{what} failed (HRESULT 0x{hr:X8})", hr);
    }

    // -------------------------------------------------------------------- interop

    private const uint D3D_DRIVER_TYPE_HARDWARE = 1;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const uint DXGI_FORMAT_B8G8R8X8_UNORM = 88;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_CPU_ACCESS_READ = 0x20000;
    private const uint D3D11_MAP_READ = 1;

    private const uint DXGI_MODE_ROTATION_IDENTITY = 1;
    private const uint DXGI_MODE_ROTATION_ROTATE90 = 2;
    private const uint DXGI_MODE_ROTATION_ROTATE180 = 3;
    private const uint DXGI_MODE_ROTATION_ROTATE270 = 4;

    private const int DXGI_ERROR_UNSUPPORTED = unchecked((int)0x887A0004);
    private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    private const int DXGI_ERROR_NOT_CURRENTLY_AVAILABLE = unchecked((int)0x887A0022);
    private const int DXGI_ERROR_SESSION_DISCONNECTED = unchecked((int)0x887A0028);

    // Two different HRESULTs both mean "denied". E_ACCESSDENIED is the one MSDN
    // documents for DuplicateOutput; DXGI_ERROR_ACCESS_DENIED is the DXGI-specific
    // value and AcquireNextFrame can return it. Only the first was handled, so the
    // second fell through to a bare COMException with no explanation.
    private const int DXGI_ERROR_ACCESS_DENIED = unchecked((int)0x887A002B);
    private const int E_ACCESSDENIED = unchecked((int)0x80070005);

    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    /// <summary>
    /// Must stay blittable: it is filled through a raw pointer, so a managed string
    /// field here would be marshalled into a copy and the name would never match.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTPUT_DESC
    {
        public fixed char DeviceName[32];
        public int left, top, right, bottom;
        public int AttachedToDesktop;
        public uint Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public int PointerPositionX, PointerPositionY;
        public int PointerVisible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    /// <summary>
    /// DXGI_OUTDUPL_DESC. ModeDesc is flattened: DXGI_MODE_DESC is Width, Height, a
    /// DXGI_RATIONAL refresh rate of two UINTs, Format, ScanlineOrdering and Scaling,
    /// so the whole thing is nine 4-byte fields with no padding.
    ///
    /// ModeWidth/ModeHeight describe the UNROTATED desktop surface, which is the space
    /// the copy box is expressed in, and Rotation says how it is presented.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_DESC
    {
        public uint ModeWidth;
        public uint ModeHeight;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public uint Format;
        public uint ScanlineOrdering;
        public uint Scaling;
        public uint Rotation;
        public int DesktopImageInSystemMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format;
        public uint SampleDescCount, SampleDescQuality;
        public uint Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_BOX
    {
        public uint left, top, front, right, bottom, back;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, uint driverType, IntPtr software,
                                                uint flags, IntPtr featureLevels,
                                                uint featureLevelCount, uint sdkVersion,
                                                out IntPtr device, out uint featureLevel,
                                                out IntPtr immediateContext);
}
