using HidSharp;

namespace BatteryTray;

/// <param name="Slot">Fixed key the skin binds to: MOUSE, BUDSL, BUDSR, BUDSC.</param>
/// <param name="Percent">0..100, or -1 when the device is not currently linked.</param>
/// <param name="Detail">Optional extra text for the hover tooltip.</param>
public record BatteryStatus(string Slot, string DeviceName, int Percent, bool Charging, string? Detail = null);

/// <summary>
/// Battery query for Razer wireless devices over the reverse-engineered
/// Razer HID protocol (as documented by the OpenRazer project).
/// A 90-byte feature report is sent on the vendor interface:
///   [0]=status [1]=transaction id [2,3]=remaining packets [4]=protocol type
///   [5]=data size [6]=command class [7]=command id [8..87]=args
///   [88]=crc (xor of bytes 2..87) [89]=reserved
/// Battery level:  class 0x07 cmd 0x80 -> response args[1] = 0..255
/// Charging state: class 0x07 cmd 0x84 -> response args[1] = 0/1
/// </summary>
public static class RazerBattery
{
    private const int VendorId = 0x1532;
    private const int ReportLen = 90;
    // Transaction ids differ per device generation; probe in this order.
    private static readonly byte[] TransactionIds = { 0x1f, 0x3f, 0x9f, 0xff, 0x08 };
    // Remember which transaction id worked per device path.
    private static readonly Dictionary<string, byte> KnownTids = new();

    public static List<BatteryStatus> QueryAll(Action<string>? log = null)
    {
        var results = new List<BatteryStatus>();
        var seenProducts = new HashSet<string>();

        foreach (var dev in DeviceList.Local.GetHidDevices(VendorId))
        {
            int featLen;
            try { featLen = dev.GetMaxFeatureReportLength(); }
            catch { continue; }
            log?.Invoke($"hid PID={dev.ProductID:X4} featLen={featLen} path={dev.DevicePath}");
            if (featLen < ReportLen + 1) continue; // vendor control interface only

            string product;
            try { product = dev.GetProductName() ?? $"Razer {dev.ProductID:X4}"; }
            catch { product = $"Razer {dev.ProductID:X4}"; }
            string key = $"{dev.ProductID:X4}";
            if (seenProducts.Contains(key)) continue;

            log?.Invoke($"probing {product} (PID {dev.ProductID:X4}) at {dev.DevicePath}");
            var status = QueryDevice(dev, product, log);
            if (status != null)
            {
                results.Add(status);
                seenProducts.Add(key);
            }
        }
        return results;
    }

    private static BatteryStatus? QueryDevice(HidDevice dev, string product, Action<string>? log)
    {
        HidStream? stream = null;
        try
        {
            if (!dev.TryOpen(out stream)) return null;
            stream.ReadTimeout = stream.WriteTimeout = 1000;

            IEnumerable<byte> tids = KnownTids.TryGetValue(dev.DevicePath, out var known)
                ? new[] { known } : TransactionIds;

            foreach (byte tid in tids)
            {
                var level = Exchange(stream, tid, 0x07, 0x80, log);
                if (level == null) continue;

                KnownTids[dev.DevicePath] = tid;
                int percent = (int)Math.Round(level.Value / 255.0 * 100);
                bool charging = Exchange(stream, tid, 0x07, 0x84, log) == 1;
                log?.Invoke($"  ok tid=0x{tid:X2} raw={level} -> {percent}% charging={charging}");
                // Only the mouse has a slot in the skin today; other Razer
                // devices still get queried but are not displayed.
                string slot = product.Contains("Viper", StringComparison.OrdinalIgnoreCase) ? "MOUSE" : "";
                return new BatteryStatus(slot, product, percent, charging);
            }
            return null;
        }
        catch (Exception ex)
        {
            log?.Invoke($"  error: {ex.Message}");
            return null;
        }
        finally { stream?.Dispose(); }
    }

    /// <summary>Send one command and return response args[1], or null on failure.</summary>
    private static byte? Exchange(HidStream stream, byte tid, byte cls, byte cmd, Action<string>? log)
    {
        var buf = new byte[ReportLen + 1]; // [0] = HID report id 0
        buf[1 + 0] = 0x00;                 // status: new command
        buf[1 + 1] = tid;
        buf[1 + 5] = 0x02;                 // data size
        buf[1 + 6] = cls;
        buf[1 + 7] = cmd;
        buf[1 + 88] = Crc(buf);

        try
        {
            stream.SetFeature(buf);
            Thread.Sleep(60);
            var resp = new byte[ReportLen + 1];
            stream.GetFeature(resp);

            byte status = resp[1 + 0];
            if (status != 0x02) { log?.Invoke($"  tid=0x{tid:X2} cls=0x{cls:X2} cmd=0x{cmd:X2} status=0x{status:X2}"); return null; }
            if (resp[1 + 6] != cls || resp[1 + 7] != cmd) return null;
            return resp[1 + 9]; // args[1]
        }
        catch (Exception ex)
        {
            log?.Invoke($"  tid=0x{tid:X2} io: {ex.Message}");
            return null;
        }
    }

    private static byte Crc(byte[] buf)
    {
        byte crc = 0;
        for (int i = 2; i < 88; i++) crc ^= buf[1 + i];
        return crc;
    }
}
