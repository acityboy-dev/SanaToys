using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace US88.Core;

/// <summary>
/// Minimal WinUSB bulk device wrapper.
///
/// The panel binds to Microsoft's WinUSB driver (verified: Service = WINUSB,
/// compatible ID USB\MS_COMP_WINUSB), so no third-party driver is required.
/// This type does device discovery, opens the WinUSB interface, and does
/// timeout-bounded bulk reads and writes. It deliberately exposes nothing else:
/// no control transfers, no device reset, no firmware paths.
/// </summary>
public sealed class WinUsbDevice : IDisposable
{
    // Device interface GUID registered for this panel, read from
    // HKLM\SYSTEM\CurrentControlSet\Enum\USB\VID_1CBE&PID_A088\<serial>\
    //   Device Parameters\DeviceInterfaceGUID
    // (This is GUID_DEVCLASS_USBDEVICE, published via the device's MS OS
    // descriptors.)
    private static readonly Guid InterfaceGuidUsbDevice =
        new("88BAE032-5A81-49F0-BC3D-A4FF138216D6");

    // GUID_DEVINTERFACE_USB_DEVICE -- the generic USB device interface. Used as
    // a fallback so discovery still works if the panel's registered interface
    // GUID ever differs from the one above.
    private static readonly Guid InterfaceGuidGenericUsb =
        new("A5DCBF10-6530-11D2-901F-00C04FB951ED");

    private SafeFileHandle? _deviceHandle;
    private IntPtr _winUsbHandle = IntPtr.Zero;
    private readonly byte _epOut;
    private readonly byte _epIn;

    public string DevicePath { get; private set; } = "";

    /// <summary>
    /// Endpoints default to the panel's. The LED ring is a separate USB device on the
    /// same product and happens to use the same addresses but a 64-byte max packet,
    /// so the addresses are constructor parameters rather than constants.
    /// </summary>
    public WinUsbDevice(byte endpointOut = Us88Protocol.EndpointOut,
                        byte endpointIn = Us88Protocol.EndpointIn)
    {
        _epOut = endpointOut;
        _epIn = endpointIn;
    }

    /// <summary>
    /// Enumerate present device interface paths whose path contains the given
    /// VID/PID. Purely a Windows configuration query -- nothing is sent to any
    /// device.
    /// </summary>
    public static List<string> FindPaths(ushort vid, ushort pid)
    {
        var needle = $"vid_{vid:x4}&pid_{pid:x4}";
        var results = new List<string>();
        foreach (var guid in new[] { InterfaceGuidUsbDevice, InterfaceGuidGenericUsb })
        {
            foreach (var path in EnumerateInterfaces(guid))
            {
                if (path.Contains(needle, StringComparison.OrdinalIgnoreCase) &&
                    !results.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    results.Add(path);
                }
            }
            if (results.Count > 0) break;   // first GUID that yields a match wins
        }
        return results;
    }

    private static List<string> EnumerateInterfaces(Guid interfaceGuid)
    {
        var list = new List<string>();
        var set = SetupDiGetClassDevs(ref interfaceGuid, null, IntPtr.Zero,
                                      DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == INVALID_HANDLE_VALUE) return list;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref interfaceGuid,
                                                          i, ref data); i++)
            {
                // First call obtains the required buffer size.
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0,
                                                out int needed, IntPtr.Zero);
                if (needed <= 0) continue;
                var buffer = Marshal.AllocHGlobal(needed);
                try
                {
                    // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W is 6 on x86 and
                    // 8 on x64: DWORD cbSize + WCHAR DevicePath[ANYSIZE_ARRAY],
                    // with the struct 8-byte aligned on 64-bit.
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, needed,
                                                        out _, IntPtr.Zero))
                    {
                        var str = Marshal.PtrToStringUni(buffer + 4);
                        if (!string.IsNullOrEmpty(str)) list.Add(str);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return list;
    }

    /// <summary>
    /// Open the device. Throws <see cref="DeviceBusyException"/> when another
    /// process (typically L-Connect 3) already holds the WinUSB interface --
    /// WinUSB access is exclusive.
    /// </summary>
    public void Open(string devicePath, int timeoutMs)
    {
        _deviceHandle = CreateFile(devicePath,
                                   GENERIC_READ | GENERIC_WRITE,
                                   FILE_SHARE_READ | FILE_SHARE_WRITE,
                                   IntPtr.Zero,
                                   OPEN_EXISTING,
                                   FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OVERLAPPED,
                                   IntPtr.Zero);
        if (_deviceHandle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            _deviceHandle = null;
            // 5 = ACCESS_DENIED, 32 = SHARING_VIOLATION: the interface is claimed.
            if (err is 5 or 32)
                throw new DeviceBusyException(
                    $"장치를 열 수 없습니다 (Win32 error {err}). " +
                    "WinUSB 접근은 배타적입니다. L-Connect 3 가 장치를 " +
                    "점유하고 있을 가능성이 높습니다.");
            throw new Win32Exception(err, $"CreateFile failed on {devicePath}");
        }

        if (!WinUsb_Initialize(_deviceHandle, out _winUsbHandle))
        {
            int err = Marshal.GetLastWin32Error();
            _deviceHandle.Dispose();
            _deviceHandle = null;
            throw new Win32Exception(err, "WinUsb_Initialize failed");
        }

        DevicePath = devicePath;

        // Discard anything a previous session left queued on the IN pipe.
        //
        // The panel answers every command with a 512-byte response followed by a
        // zero-length packet. If a process dies between the write and the read --
        // which is exactly what an aborted test run does -- those bytes stay
        // queued, and the next session reads them as the answer to a command it
        // never sent. The symptom is a response whose opcode echo belongs to some
        // earlier command, with a stale uptime value.
        SetTimeout(timeoutMs);

        // Clear any halt the previous session left on the pipes, and let WinUSB clear
        // future ones itself.
        //
        // This is why it matters: WinUSB does not clear a stalled pipe by default, so a
        // halt survives process exit and every later session inherits it. The symptom is
        // that opening succeeds and then the FIRST write fails with ERROR_SEM_TIMEOUT
        // (121) forever after -- which is exactly how the LED ring behaved once a
        // session had died mid-transfer.
        //
        // WinUsb_ResetPipe is endpoint-level: it is the standard CLEAR_FEATURE
        // (ENDPOINT_HALT), not a device reset and not a vendor command, so it stays
        // inside this project's safety rules.
        ResetPipes();
        SetPipeFlag(_epOut, AUTO_CLEAR_STALL, true);
        SetPipeFlag(_epIn, AUTO_CLEAR_STALL, true);

        DrainInput();
        SetTimeout(timeoutMs);
    }

    /// <summary>Clear a halt condition on both pipes. Sends no vendor command.</summary>
    public void ResetPipes()
    {
        if (_winUsbHandle == IntPtr.Zero) return;
        foreach (var pipe in new[] { _epOut, _epIn })
        {
            WinUsb_AbortPipe(_winUsbHandle, pipe);
            WinUsb_ResetPipe(_winUsbHandle, pipe);
        }
    }

    private void SetPipeFlag(byte pipe, uint policyType, bool value)
    {
        byte v = value ? (byte)1 : (byte)0;
        // Boolean policies take a single byte, not a DWORD.
        WinUsb_SetPipePolicyByte(_winUsbHandle, pipe, policyType, 1, ref v);
    }

    /// <summary>
    /// Read and discard everything currently queued on the IN pipe.
    ///
    /// Reads only: nothing is transmitted. Uses a short timeout so an already
    /// empty pipe costs little, and stops at the first read that yields nothing.
    /// Returns the number of bytes discarded.
    /// </summary>
    public int DrainInput(int shortTimeoutMs = 50, int maxReads = 16)
    {
        if (_winUsbHandle == IntPtr.Zero) return 0;

        uint value = (uint)shortTimeoutMs;
        WinUsb_SetPipePolicy(_winUsbHandle, _epIn, PIPE_TRANSFER_TIMEOUT,
                             sizeof(uint), ref value);

        var scratch = new byte[Us88Protocol.ResponseLength];   // large enough for either device
        int discarded = 0;
        for (int i = 0; i < maxReads; i++)
        {
            // Only a failed read (timeout) means the pipe is empty. A zero-length
            // read does NOT: the panel terminates each response with a ZLP, so
            // stopping at the first zero would leave the real 512-byte response
            // sitting in the queue -- which is the very desync this drain exists
            // to prevent.
            if (!WinUsb_ReadPipe(_winUsbHandle, _epIn, scratch,
                                 (uint)scratch.Length, out uint read, IntPtr.Zero))
                break;
            discarded += (int)read;
        }
        return discarded;
    }

    /// <summary>
    /// Bound every transfer with a timeout, so a wedged device can never hang
    /// the caller indefinitely.
    /// </summary>
    public void SetTimeout(int timeoutMs) => SetTimeouts(timeoutMs, timeoutMs);

    /// <summary>
    /// Set the transfer timeout per direction.
    ///
    /// One value for both is the wrong shape for this device. A frame write is a single
    /// bulk transfer of up to 200 KB and deserves room; the 512-byte response arrives in
    /// well under a millisecond when it arrives at all. Giving the IN pipe the same
    /// generous timeout as the OUT pipe means that when the panel does stop answering,
    /// the whole of that timeout is spent finding out -- and during it the panel sits on
    /// whatever it last displayed.
    /// </summary>
    public void SetTimeouts(int outMs, int inMs)
    {
        foreach (var (pipe, ms) in new[] { (_epOut, outMs), (_epIn, inMs) })
        {
            uint value = (uint)ms;
            if (!WinUsb_SetPipePolicy(_winUsbHandle, pipe, PIPE_TRANSFER_TIMEOUT,
                                      sizeof(uint), ref value))
                throw new Win32Exception(Marshal.GetLastWin32Error(),
                                         $"SetPipePolicy(PIPE_TRANSFER_TIMEOUT) on 0x{pipe:X2}");
        }
    }

    public void Write(byte[] data, int length)
    {
        EnsureOpen();
        if (!WinUsb_WritePipe(_winUsbHandle, _epOut, data,
                              (uint)length, out uint written, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                                     $"WinUsb_WritePipe ({length} bytes)");
        if (written != (uint)length)
            throw new IOException($"short write: {written} of {length} bytes");
    }

    public int Read(byte[] buffer, int length)
    {
        EnsureOpen();
        if (!WinUsb_ReadPipe(_winUsbHandle, _epIn, buffer,
                             (uint)length, out uint read, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                                     $"WinUsb_ReadPipe ({length} bytes)");
        return (int)read;
    }

    /// <summary>
    /// Cancel any pending transfers and discard buffered IN data. Used to get
    /// back to a known state after a timeout. This is endpoint-level cleanup
    /// only -- it is not a device reset and sends no vendor command.
    /// </summary>
    public void AbortAndFlush()
    {
        if (_winUsbHandle == IntPtr.Zero) return;
        foreach (var pipe in new[] { _epOut, _epIn })
        {
            WinUsb_AbortPipe(_winUsbHandle, pipe);
            WinUsb_FlushPipe(_winUsbHandle, pipe);
        }
    }

    public bool IsOpen => _winUsbHandle != IntPtr.Zero && _deviceHandle is { IsInvalid: false };

    private void EnsureOpen()
    {
        if (!IsOpen) throw new InvalidOperationException("device is not open");
    }

    public void Dispose()
    {
        if (_winUsbHandle != IntPtr.Zero)
        {
            WinUsb_Free(_winUsbHandle);
            _winUsbHandle = IntPtr.Zero;
        }
        _deviceHandle?.Dispose();
        _deviceHandle = null;
    }

    // ----------------------------------------------------------------- P/Invoke

    private const int DIGCF_PRESENT = 0x02;
    private const int DIGCF_DEVICEINTERFACE = 0x10;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x01;
    private const uint FILE_SHARE_WRITE = 0x02;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const uint PIPE_TRANSFER_TIMEOUT = 0x03;
    private const uint AUTO_CLEAR_STALL = 0x02;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator,
                                                     IntPtr hwndParent, int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData,
                                                           ref Guid interfaceClassGuid, uint memberIndex,
                                                           ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet,
                                                               ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
                                                               IntPtr deviceInterfaceDetailData,
                                                               int deviceInterfaceDetailDataSize,
                                                               out int requiredSize,
                                                               IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess,
                                                    uint shareMode, IntPtr securityAttributes,
                                                    uint creationDisposition, uint flagsAndAttributes,
                                                    IntPtr templateFile);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(SafeFileHandle deviceHandle, out IntPtr interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Free(IntPtr interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_WritePipe(IntPtr interfaceHandle, byte pipeId, byte[] buffer,
                                                uint bufferLength, out uint lengthTransferred,
                                                IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ReadPipe(IntPtr interfaceHandle, byte pipeId, byte[] buffer,
                                               uint bufferLength, out uint lengthTransferred,
                                               IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr interfaceHandle, byte pipeId,
                                                    uint policyType, uint valueLength, ref uint value);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_AbortPipe(IntPtr interfaceHandle, byte pipeId);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ResetPipe(IntPtr interfaceHandle, byte pipeId);

    [DllImport("winusb.dll", EntryPoint = "WinUsb_SetPipePolicy", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicyByte(IntPtr interfaceHandle, byte pipeId,
                                                        uint policyType, uint valueLength,
                                                        ref byte value);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_FlushPipe(IntPtr interfaceHandle, byte pipeId);
}

/// <summary>Raised when the WinUSB interface is already claimed by another process.</summary>
public sealed class DeviceBusyException(string message) : Exception(message);
