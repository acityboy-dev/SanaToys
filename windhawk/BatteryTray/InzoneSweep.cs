using System.Text;
using HidSharp;

namespace BatteryTray;

/// <summary>
/// Diagnostic sweep for the INZONE dongle: sends GET commands for a few event
/// ids across both destination addresses and logs every inbound frame, so the
/// working combination can be identified. Read-only commands only.
/// </summary>
public static class InzoneSweep
{
    public static string Run()
    {
        var sb = new StringBuilder();
        var dev = InzoneBattery.Candidates().FirstOrDefault();
        if (dev == null) return "no candidate interface";
        sb.AppendLine($"device: {dev.DevicePath}");
        sb.AppendLine($"in={dev.GetMaxInputReportLength()} out={dev.GetMaxOutputReportLength()}");

        if (!dev.TryOpen(out var stream)) return "open failed";
        using (stream)
        {
            stream.ReadTimeout = 200;

            // Drain anything already queued (unsolicited notifications).
            sb.AppendLine("--- passive drain 2s ---");
            Drain(stream, sb, 2.0);

            byte[] dsts = { 0x02, 0x04 };           // TX (dongle), RX (buds)
            byte[] events = { 0x01, 0x02, 0x04, 0x06 }; // connect, model, battery, part1

            foreach (byte dst in dsts)
                foreach (byte ev in events)
                {
                    var pkt = Build(dst, ev, 0x01);
                    var buf = new byte[dev.GetMaxOutputReportLength()];
                    buf[0] = 0x02;
                    buf[1] = (byte)pkt.Length;
                    Array.Copy(pkt, 0, buf, 2, pkt.Length);
                    sb.AppendLine($">>> dst=0x{dst:X2} ev=0x{ev:X2}: {Convert.ToHexString(pkt)}");
                    try { stream.Write(buf); }
                    catch (Exception ex) { sb.AppendLine($"    write err: {ex.Message}"); continue; }
                    Drain(stream, sb, 1.0);
                }
        }
        return sb.ToString();
    }

    private static void Drain(HidStream stream, StringBuilder sb, double seconds)
    {
        var deadline = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < deadline)
        {
            try
            {
                var buf = new byte[stream.Device.GetMaxInputReportLength()];
                int n = stream.Read(buf, 0, buf.Length);
                if (n > 0) sb.AppendLine($"<<< [{n}] {Convert.ToHexString(buf.AsSpan(0, Math.Min(n, 32)).ToArray())}");
            }
            catch (TimeoutException) { }
            catch (Exception ex) { sb.AppendLine($"<<< err {ex.Message}"); return; }
        }
    }

    private static byte[] Build(byte dst, byte eventId, byte eventType)
    {
        var a = new byte[12];
        a[0] = 0x01;
        a[1] = 0x00; a[2] = 0xFC;
        a[3] = 8;
        a[4] = 0x96; a[5] = 0xC3;
        a[6] = (byte)((dst << 4) | 0x01);
        a[7] = eventId;
        a[8] = eventType;
        int sum = 0;
        for (int i = 4; i < a.Length - 1; i++) sum += a[i];
        a[^1] = (byte)(sum & 0xFF);
        return a;
    }
}
