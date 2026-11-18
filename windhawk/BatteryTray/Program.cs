using System.Globalization;
using System.Text;
using System.Text.Json;
using HidSharp;

namespace BatteryTray;

/// <summary>
/// Headless battery collector. Publishes the levels of the supported wireless
/// devices to C:\ProgramData\BatteryTray for a Rainmeter skin to display:
///   status.txt  - flat key=value, what the skin's WebParser reads
///   status.json - same data, for anything else that wants it
///
/// The INZONE buds are watched by an event-driven monitor so a disconnect
/// (buds back in the case, dongle unplugged) shows up within a few seconds;
/// the Razer mouse has no such channel and is polled.
/// </summary>
internal static class Program
{
    internal static readonly string DataDir = @"C:\ProgramData\BatteryTray";
    private static readonly TimeSpan RazerPollInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RazerChargingPollInterval = TimeSpan.FromSeconds(20);

    [STAThread]
    private static void Main(string[] args)
    {
        Directory.CreateDirectory(DataDir);

        if (args.Contains("--query")) { RunQueryMode(); return; }
        if (args.Contains("--dump"))
        {
            int i = Array.IndexOf(args, "--dump");
            int vid = 0x1532, pid = 0x0550;
            if (i + 2 < args.Length) { vid = Convert.ToInt32(args[i + 1], 16); pid = Convert.ToInt32(args[i + 2], 16); }
            File.WriteAllText(Path.Combine(DataDir, "hid-dump.txt"), HidDump.Run(vid, pid), Encoding.UTF8);
            return;
        }
        if (args.Contains("--listen"))
        {
            int i = Array.IndexOf(args, "--listen");
            int vid = Convert.ToInt32(args[i + 1], 16);
            int pid = Convert.ToInt32(args[i + 2], 16);
            int secs = args.Length > i + 3 && int.TryParse(args[i + 3], out var s) ? s : 20;
            File.WriteAllText(Path.Combine(DataDir, "hid-listen.txt"), HidDump.Listen(vid, pid, secs), Encoding.UTF8);
            return;
        }
        if (args.Contains("--sweep"))
        {
            File.WriteAllText(Path.Combine(DataDir, "sweep.txt"), InzoneSweep.Run(), Encoding.UTF8);
            return;
        }

        using var mutex = new Mutex(true, @"Local\BatteryTraySingleton", out bool fresh);
        if (!fresh) return;

        var store = new StatusStore();
        using var cts = new CancellationTokenSource();

        var monitor = new InzoneMonitor(s => store.Publish(s, "inzone"));
        var monitorThread = new Thread(() => monitor.Run(cts.Token)) { IsBackground = true, Name = "inzone" };
        monitorThread.Start();

        // AirPods share the buds slots with INZONE; the store shows whichever
        // source is actually connected.
        var airpods = new AirPodsMonitor(s => store.Publish(s, "airpods"));
        var airpodsThread = new Thread(() => airpods.Run(cts.Token)) { IsBackground = true, Name = "airpods" };
        airpodsThread.Start();

        // A USB arrival/removal is worth re-checking both families right away:
        // plugging the mouse in with a cable is exactly such an event.
        using var deviceChanged = new ManualResetEventSlim(false);
        DeviceList.Local.Changed += (_, _) => { monitor.Poke(); deviceChanged.Set(); };

        while (!cts.IsCancellationRequested)
        {
            List<BatteryStatus> razer;
            try { razer = RazerBattery.QueryAll(); }
            catch { razer = new List<BatteryStatus>(); }
            store.Publish(razer.Count > 0
                ? razer
                : new List<BatteryStatus> { new("MOUSE", "마우스", -1, false) });

            if (args.Contains("--once")) return;

            // While charging the level actually moves, so look more often.
            bool charging = razer.Any(r => r.Charging);
            deviceChanged.Wait(charging ? RazerChargingPollInterval : RazerPollInterval);
            deviceChanged.Reset();
        }
    }

    /// <summary>Diagnostic one-shot: query everything with logging.</summary>
    private static void RunQueryMode()
    {
        var sb = new StringBuilder();
        void Log(string s) => sb.AppendLine(s);
        try
        {
            var results = new List<BatteryStatus>();
            try { results.AddRange(RazerBattery.QueryAll(Log)); }
            catch (Exception ex) { Log("razer failed: " + ex.Message); }
            try { results.AddRange(InzoneBattery.QueryAll(Log)); }
            catch (Exception ex) { Log("inzone failed: " + ex.Message); }

            Log("--- results ---");
            foreach (var r in results)
                Log($"[{r.Slot}] {r.DeviceName}: {r.Detail ?? (r.Percent < 0 ? "연결 해제" : r.Percent + "%")}");
            if (results.Count == 0) Log("(no devices answered)");

            var store = new StatusStore();
            store.Publish(results);
        }
        catch (Exception ex) { Log("FATAL: " + ex); }
        File.WriteAllText(Path.Combine(DataDir, "query-result.txt"), sb.ToString(), Encoding.UTF8);
    }
}

/// <summary>
/// Holds the newest reading per slot and rewrites the skin's data files
/// whenever something actually changes.
/// </summary>
internal sealed class StatusStore
{
    private static readonly (string Key, string Fallback)[] Slots =
    {
        ("MOUSE", "마우스"),
        ("BUDSL", "INZONE Buds L"),
        ("BUDSR", "INZONE Buds R"),
    };

    /// <summary>
    /// Rainmeter here reads skin and data files as system ANSI (CP949), not
    /// UTF-8 — writing UTF-8 turns the Korean labels and the separator into
    /// mojibake.
    /// </summary>
    private static readonly Encoding AnsiEncoding = GetAnsi();

    // Newest reading per slot and source. Several sources may feed one slot
    // (INZONE and AirPods both feed BUDSL/BUDSR); _latest is the one shown.
    private readonly Dictionary<(string Slot, string Source), BatteryStatus> _bySource = new();
    private readonly Dictionary<(string Slot, string Source), long> _stamp = new();
    private readonly Dictionary<string, BatteryStatus> _latest = new();
    private readonly object _gate = new();
    private string _lastRendered = "";
    private long _sequence;

    public void Publish(IEnumerable<BatteryStatus> statuses) => Publish(statuses, "default");

    public void Publish(IEnumerable<BatteryStatus> statuses, string source)
    {
        lock (_gate)
        {
            foreach (var s in statuses)
            {
                if (string.IsNullOrEmpty(s.Slot)) continue;
                _bySource[(s.Slot, source)] = s;
                _stamp[(s.Slot, source)] = ++_sequence;
            }
            // Per slot: the most recently updated connected source, else the
            // most recently updated one.
            foreach (var slot in _bySource.Keys.Select(k => k.Slot).Distinct().ToList())
            {
                var pick = _bySource.Where(kv => kv.Key.Slot == slot)
                    .OrderByDescending(kv => kv.Value.Percent >= 0)
                    .ThenByDescending(kv => _stamp[kv.Key])
                    .First().Value;
                _latest[slot] = pick;
            }

            string body = Render();
            if (body == _lastRendered) return;   // nothing changed but the clock
            _lastRendered = body;
            WriteFiles(body);
        }
    }

    private string Render()
    {
        var sb = new StringBuilder();
        foreach (var (key, fallback) in Slots)
        {
            _latest.TryGetValue(key, out var r);
            string name = r?.DeviceName ?? fallback;
            int pct = r?.Percent ?? -1;
            string text = r == null || r.Percent < 0
                ? "연결 해제"
                : r.Detail ?? $"{r.Percent}%{(r.Charging ? "  충전 중" : "")}";

            sb.Append(key).Append("_NAME=").Append(name).Append('\n');
            sb.Append(key).Append("_TEXT=").Append(text).Append('\n');
            sb.Append(key).Append("_PCT=").Append(pct).Append('\n');
            // Separate flag so the skin can draw a charging bolt without
            // having to parse the human-readable text.
            sb.Append(key).Append("_CHG=").Append(r is { Charging: true } ? 1 : 0).Append('\n');
        }
        return sb.ToString();
    }

    private void WriteFiles(string body)
    {
        string stamped = "UPDATED=" + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) + "\n" + body;
        Safe(() => File.WriteAllText(Path.Combine(Program.DataDir, "status.txt"), stamped, AnsiEncoding));

        Safe(() =>
        {
            var payload = new
            {
                updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                devices = _latest.Values.Select(r => new
                {
                    slot = r.Slot,
                    name = r.DeviceName,
                    percent = r.Percent,
                    charging = r.Charging,
                    connected = r.Percent >= 0,
                    detail = r.Detail,
                }),
            };
            File.WriteAllText(Path.Combine(Program.DataDir, "status.json"),
                JsonSerializer.Serialize(payload, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
        });
    }

    private static Encoding GetAnsi()
    {
        try
        {
            Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)GetACP());
        }
        catch { return new UTF8Encoding(false); }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetACP();

    private static void Safe(Action a) { try { a(); } catch { /* transient file lock */ } }
}
