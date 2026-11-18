using System.Text;
using HidSharp;

namespace BatteryTray;

/// <summary>
/// Read-only dump of every HID interface for a given vendor/product, including
/// usage pages, report ids and lengths. Used to work out which interface (if
/// any) carries a device's control channel.
/// </summary>
public static class HidDump
{
    /// <summary>Passively log inbound reports; sends nothing to the device.</summary>
    public static string Listen(int vid, int pid, int seconds)
    {
        var sb = new StringBuilder();
        var opened = new List<(HidDevice dev, HidStream stream)>();
        foreach (var dev in DeviceList.Local.GetHidDevices(vid, pid))
        {
            int inLen = 0;
            try { inLen = dev.GetMaxInputReportLength(); } catch { }
            if (inLen <= 0) continue;
            if (!dev.TryOpen(out var s)) { sb.AppendLine($"open failed {dev.DevicePath}"); continue; }
            s.ReadTimeout = 150;
            opened.Add((dev, s));
            sb.AppendLine($"listening on {dev.DevicePath} (in={inLen})");
        }

        var counts = new Dictionary<string, int>();
        var deadline = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < deadline)
            foreach (var (dev, stream) in opened)
            {
                try
                {
                    var buf = new byte[dev.GetMaxInputReportLength()];
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) continue;
                    string hex = Convert.ToHexString(buf.AsSpan(0, n).ToArray());
                    counts[hex] = counts.GetValueOrDefault(hex) + 1;
                    if (counts[hex] <= 4) sb.AppendLine($"IN [{n}] {hex}");
                }
                catch (TimeoutException) { }
                catch (Exception ex) { sb.AppendLine($"err {ex.Message}"); }
            }

        sb.AppendLine("=== frame frequency ===");
        foreach (var (k, v) in counts.OrderByDescending(p => p.Value))
            sb.AppendLine($"x{v}  {k}");

        foreach (var (_, s) in opened) s.Dispose();
        return sb.ToString();
    }

    public static string Run(int vid, int pid)
    {
        var sb = new StringBuilder();
        var devices = DeviceList.Local.GetHidDevices(vid, pid).ToList();
        sb.AppendLine($"VID {vid:X4} PID {pid:X4}: {devices.Count} interfaces");

        foreach (var dev in devices)
        {
            sb.AppendLine($"--- {dev.DevicePath}");
            try { sb.AppendLine($"    product='{dev.GetProductName()}' mfr='{dev.GetManufacturer()}'"); } catch { }
            int inLen = 0, outLen = 0, featLen = 0;
            try { inLen = dev.GetMaxInputReportLength(); } catch { }
            try { outLen = dev.GetMaxOutputReportLength(); } catch { }
            try { featLen = dev.GetMaxFeatureReportLength(); } catch { }
            sb.AppendLine($"    maxIn={inLen} maxOut={outLen} maxFeat={featLen}");

            try
            {
                var rd = dev.GetReportDescriptor();
                foreach (var item in rd.DeviceItems)
                {
                    var usages = string.Join(",", item.Usages.GetAllValues().Select(u => $"0x{u:X8}"));
                    sb.AppendLine($"    collection usages: {usages}");
                }
                foreach (var rep in rd.Reports)
                    sb.AppendLine($"    report type={rep.ReportType} id=0x{rep.ReportID:X2} len={rep.Length}");
            }
            catch (Exception ex) { sb.AppendLine($"    descriptor error: {ex.Message}"); }

            // Try feature GET on plausible ids even when the descriptor declares
            // none - some Razer devices answer anyway.
            if (dev.TryOpen(out var stream))
            {
                using (stream)
                {
                    stream.ReadTimeout = 300;
                    foreach (byte id in new byte[] { 0x00, 0x01, 0x02, 0x05, 0x07 })
                    {
                        foreach (int len in new[] { 91, 65, 33, 17 })
                        {
                            var buf = new byte[len];
                            buf[0] = id;
                            try
                            {
                                stream.GetFeature(buf);
                                sb.AppendLine($"    GETFEAT id=0x{id:X2} len={len}: {Convert.ToHexString(buf.AsSpan(0, Math.Min(len, 24)).ToArray())}");
                            }
                            catch { /* expected for unsupported ids */ }
                        }
                    }
                }
            }
            else sb.AppendLine("    (open failed)");
        }
        return sb.ToString();
    }
}
