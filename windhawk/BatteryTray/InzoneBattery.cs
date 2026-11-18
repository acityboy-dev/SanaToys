using HidSharp;

namespace BatteryTray;

/// <summary>
/// Battery query for Sony INZONE wireless headsets/earbuds over the dongle's
/// vendor HID channel. Protocol recovered from INZONE Hub's own implementation
/// (PCWidget.ViewModel.HciPacket / HciCommunication).
///
/// Transport: HID report id 0x02, 64-byte in/out reports.
/// The report header is [reportId][dataLength], payload follows.
///
/// Packet (HCI command, 12 bytes + param):
///   [0] packet type   0x01 = COMMAND, 0x04 = EVENT
///   [1..2] opcode     little endian, 0xFC00
///   [3] param length  8 + param bytes
///   [4..5] Sony key   50070 = 0xC396, little endian -> 96 C3
///   [6] address       low nibble = src, high nibble = dst (PC=1, TX=2, RX=4)
///   [7] event id      1 = link status, 2 = model, 4 = battery
///   [8] event type    GET = 1, RET = 0x10, NTFY = 0x20
///   [9..10] transaction id, little endian
///   [11..] param
///   [last] checksum   sum of bytes from offset 4 to end-1, & 0xFF
///
/// Link status lives on the dongle (TX); battery lives on the buds (RX), and
/// the buds answer only while actually linked.
///
/// BATTERY_INFO param, earbuds (6 bytes):
///   [0] status L, [1] level L, [2] status R, [3] level R,
///   [4] status case, [5] level case      (status: 0=discharging 1=charging,
///   0xFF = cell not present/unknown)
/// Headsets report only the first 2 bytes.
/// </summary>
public static class InzoneBattery
{
    internal const int VendorId = 0x054C;
    internal const byte ReportId = 0x02;
    internal const int ReportLen = 64;
    internal const ushort SonyKeyId = 50070;
    internal const byte EventIdConnectStatus = 1;
    internal const byte EventIdBatteryInfo = 4;
    internal const byte EventTypeGet = 0x01;
    internal const byte EventTypeRet = 0x10;
    internal const byte EventTypeNtfy = 0x20;
    internal const byte AddrPc = 1, AddrTx = 2, AddrRx = 4;

    /// <summary>The headset channel is the interface exposing input+output report 0x02.</summary>
    public static IEnumerable<HidDevice> Candidates() =>
        DeviceList.Local.GetHidDevices(VendorId).Where(d =>
        {
            try
            {
                if (d.GetMaxOutputReportLength() < ReportLen || d.GetMaxInputReportLength() < ReportLen)
                    return false;
                var rd = d.GetReportDescriptor();
                return rd.Reports.Any(r => r.ReportType == HidSharp.Reports.ReportType.Output && r.ReportID == ReportId)
                    && rd.Reports.Any(r => r.ReportType == HidSharp.Reports.ReportType.Input && r.ReportID == ReportId);
            }
            catch { return false; }
        });

    /// <summary>One-shot query; used by --query.</summary>
    public static List<BatteryStatus> QueryAll(Action<string>? log = null)
    {
        var results = new List<BatteryStatus>();
        foreach (var dev in Candidates())
        {
            using var session = InzoneSession.Open(dev, log);
            if (session == null) continue;
            results.AddRange(session.ReadStatus());
        }
        return results;
    }

    /// <summary>Friendly name; the vendor interface itself reports only "Hid Interface".</summary>
    internal static string Clean(string product)
    {
        string p = product.Replace("Sony ", "").Replace(" - Game", "").Replace(" - Chat", "").Trim();
        return string.IsNullOrEmpty(p) || p.Equals("Hid Interface", StringComparison.OrdinalIgnoreCase)
            ? "INZONE Buds" : p;
    }

    /// <summary>A cell reports 0xFF for "unknown" in either field when absent.</summary>
    internal static bool IsValid(byte status, byte level) => status != 0xFF && level <= 100;

    internal static byte[] BuildCommand(byte dst, byte eventId, byte eventType, byte[] param)
    {
        var a = new byte[param.Length + 12];
        a[0] = 0x01;                                    // COMMAND
        a[1] = 0x00; a[2] = 0xFC;                       // opcode 0xFC00
        a[3] = (byte)(8 + param.Length);
        a[4] = (byte)(SonyKeyId & 0xFF);
        a[5] = (byte)(SonyKeyId >> 8);
        a[6] = (byte)((dst << 4) | AddrPc);
        a[7] = eventId;
        a[8] = eventType;
        Array.Copy(param, 0, a, 11, param.Length);
        int sum = 0;
        for (int i = 4; i < a.Length - 1; i++) sum += a[i];
        a[^1] = (byte)(sum & 0xFF);
        return a;
    }

    /// <summary>Return (eventId, type, param) if the frame is a valid Sony reply.</summary>
    internal static (byte EventId, byte Type, byte[] Param)? ParseFrame(byte[] f)
    {
        if (f.Length < 12) return null;
        ushort key = (ushort)((f[5] << 8) | f[4]);
        if (key != SonyKeyId) return null;
        return (f[7], f[8], f.AsSpan(11, f.Length - 12).ToArray());
    }
}

/// <summary>
/// An open connection to the dongle. Requests share the read path with
/// unsolicited notifications, so callers get both through ReadFrame.
/// </summary>
public sealed class InzoneSession : IDisposable
{
    private readonly HidDevice _dev;
    private readonly HidStream _stream;
    private readonly Action<string>? _log;

    public string Name { get; }

    private InzoneSession(HidDevice dev, HidStream stream, string name, Action<string>? log)
    {
        _dev = dev; _stream = stream; Name = name; _log = log;
    }

    public static InzoneSession? Open(HidDevice dev, Action<string>? log = null)
    {
        string product;
        try { product = dev.GetProductName() ?? "INZONE"; } catch { product = "INZONE"; }
        if (!dev.TryOpen(out var stream)) { log?.Invoke("  open failed"); return null; }
        stream.ReadTimeout = 300;
        return new InzoneSession(dev, stream, InzoneBattery.Clean(product), log);
    }

    public void Dispose() => _stream.Dispose();

    public void Send(byte dst, byte eventId, byte eventType)
    {
        var pkt = InzoneBattery.BuildCommand(dst, eventId, eventType, Array.Empty<byte>());
        var buf = new byte[_dev.GetMaxOutputReportLength()];
        buf[0] = InzoneBattery.ReportId;
        buf[1] = (byte)pkt.Length;
        Array.Copy(pkt, 0, buf, 2, pkt.Length);
        _stream.Write(buf);
    }

    /// <summary>One inbound frame, or null on timeout. Throws if the device vanished.</summary>
    public byte[]? ReadFrame(int timeoutMs)
    {
        _stream.ReadTimeout = timeoutMs;
        try
        {
            var buf = new byte[_dev.GetMaxInputReportLength()];
            int n = _stream.Read(buf, 0, buf.Length);
            if (n < 3 || buf[0] != InzoneBattery.ReportId) return null;
            int len = Math.Min(buf[1], n - 2);
            return len <= 0 ? null : buf.AsSpan(2, len).ToArray();
        }
        catch (TimeoutException) { return null; }
    }

    /// <summary>Send a GET and wait for the matching reply's param.</summary>
    public byte[]? Request(byte dst, byte eventId, int timeoutMs = 1200)
    {
        Send(dst, eventId, InzoneBattery.EventTypeGet);
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var frame = ReadFrame(200);
            if (frame == null) continue;
            var parsed = InzoneBattery.ParseFrame(frame);
            if (parsed?.EventId == eventId) return parsed.Value.Param;
        }
        return null;
    }

    public bool? QueryLinked()
    {
        var link = Request(InzoneBattery.AddrTx, InzoneBattery.EventIdConnectStatus);
        if (link == null) return null;
        return link.Any(b => b == 1);
    }

    /// <summary>Full status: link check first, then battery when linked.</summary>
    public List<BatteryStatus> ReadStatus()
    {
        bool? linked = QueryLinked();
        if (linked == null) return new List<BatteryStatus>();
        if (linked == false) return Disconnected();

        var param = Request(InzoneBattery.AddrRx, InzoneBattery.EventIdBatteryInfo);
        return param == null ? Disconnected() : Interpret(param);
    }

    public List<BatteryStatus> Disconnected() => new()
    {
        new BatteryStatus("BUDSL", $"{Name} L", -1, false),
        new BatteryStatus("BUDSR", $"{Name} R", -1, false),
    };

    /// <summary>Left, right and case are reported as independent cells.</summary>
    public List<BatteryStatus> Interpret(byte[] param)
    {
        var list = new List<BatteryStatus>();
        if (param.Length < 2) return Disconnected();

        if (param.Length >= 6)
        {
            string? caseText = InzoneBattery.IsValid(param[4], param[5])
                ? $"케이스 {param[5]}%{(param[4] == 1 ? " 충전" : "")}" : null;

            foreach (var (slot, label, status, level) in new[]
            {
                ("BUDSL", "L", param[0], param[1]),
                ("BUDSR", "R", param[2], param[3]),
            })
            {
                if (!InzoneBattery.IsValid(status, level))
                {
                    list.Add(new BatteryStatus(slot, $"{Name} {label}", -1, false));
                    continue;
                }
                string detail = $"{level}%{(status == 1 ? "  충전 중" : "")}";
                if (caseText != null) detail += $"  ·  {caseText}";
                list.Add(new BatteryStatus(slot, $"{Name} {label}", level, status == 1, detail));
            }
            return list;
        }

        // Headsets report a single cell; map it onto the left slot.
        if (InzoneBattery.IsValid(param[0], param[1]))
            list.Add(new BatteryStatus("BUDSL", Name, param[1], param[0] == 1));
        else
            list.Add(new BatteryStatus("BUDSL", Name, -1, false));
        return list;
    }
}
