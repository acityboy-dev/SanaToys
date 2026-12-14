using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Enumeration;

namespace BatteryTray;

/// <summary>
/// AirPods over Bluetooth, published into the same BUDSL / BUDSR slots the
/// island already draws.
///
/// Windows has no left/right battery for AirPods, so the levels come from the
/// "proximity pairing" BLE advertisement the buds broadcast (Apple company id
/// 0x004C, type 0x07) - the same frame an iPhone uses for its battery popup.
/// Levels are in 10 % steps. The advertisement is matched to the paired buds
/// by model id (= the classic device's Bluetooth PID); a nearby stranger's
/// AirPods of the same model would also match, so the strongest signal wins.
///
/// "Connected" is the classic Bluetooth link to this PC: while it is down the
/// slots read -1 (disconnected) whatever the advertisements say.
/// </summary>
public sealed class AirPodsMonitor
{
    private const ushort AppleCompanyId = 0x004C;
    private static readonly TimeSpan AdvertisementMaxAge = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan RescanInterval = TimeSpan.FromSeconds(30);

    private readonly Action<List<BatteryStatus>> _publish;
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _wake = new(false);

    private BluetoothDevice? _device;
    private string _name = "AirPods";
    private ushort _modelId;
    private Reading? _reading;

    private readonly Dictionary<ulong, Sender> _senders = new();

    private sealed record Reading(int Left, int Right, bool ChargingLeft, bool ChargingRight, short Rssi, DateTime At);
    private sealed record Sender(double Rssi, Reading Last);

    public AirPodsMonitor(Action<List<BatteryStatus>> publish) => _publish = publish;

    public void Run(CancellationToken token)
    {
        BluetoothLEAdvertisementWatcher? watcher = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_device == null && TryAttach())
                    {
                        watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Passive };
                        watcher.Received += OnAdvertisement;
                        watcher.Start();
                    }
                    if (_device != null) PublishCurrent();
                }
                catch { /* Bluetooth radio off or busy: try again later */ }

                _wake.Wait(RescanInterval, token);
                _wake.Reset();
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            try { watcher?.Stop(); } catch { }
            _device?.Dispose();
        }
    }

    /// <summary>Find the paired AirPods. Without any, the monitor stays idle.</summary>
    private bool TryAttach()
    {
        var selector = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
        var infos = DeviceInformation.FindAllAsync(selector).AsTask().GetAwaiter().GetResult();
        foreach (var info in infos)
        {
            if (!info.Name.Contains("AirPods", StringComparison.OrdinalIgnoreCase)) continue;
            var dev = BluetoothDevice.FromIdAsync(info.Id).AsTask().GetAwaiter().GetResult();
            if (dev == null) continue;

            ushort pid = 0;   // 0 = accept any AirPods model
            try { pid = ReadPid(info); } catch { }
            lock (_gate)
            {
                _device = dev;
                _name = dev.Name;
                _modelId = pid;
            }
            dev.ConnectionStatusChanged += (_, _) => _wake.Set();
            return true;
        }
        return false;
    }

    private static ushort ReadPid(DeviceInformation info)
    {
        // System.DeviceInterface.Bluetooth.ProductId on the device's AEP.
        const string key = "System.DeviceInterface.Bluetooth.ProductId";
        var aep = DeviceInformation.CreateFromIdAsync(info.Id, new[] { key }, DeviceInformationKind.AssociationEndpoint)
            .AsTask().GetAwaiter().GetResult();
        return aep.Properties.TryGetValue(key, out var v) && v is ushort u ? u : (ushort)0;
    }

    private void OnAdvertisement(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        foreach (var md in args.Advertisement.GetManufacturerDataByCompanyId(AppleCompanyId))
        {
            var data = new byte[md.Data.Length];
            using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(md.Data)) reader.ReadBytes(data);

            var reading = Parse(data, args.RawSignalStrengthInDBm);
            if (reading == null) continue;

            bool changed;
            lock (_gate)
            {
                // Model id is little-endian: AirPods Pro PID 0x2027 arrives as 27 20.
                ushort model = (ushort)(data[3] | (data[4] << 8));
                if (_modelId != 0 && model != _modelId) continue;

                // Someone nearby may wear the same model. Track every sender
                // with a smoothed signal strength and show the closest one.
                var now = DateTime.UtcNow;
                _senders.TryGetValue(args.BluetoothAddress, out var prev);
                double rssi = prev == null ? reading.Rssi : prev.Rssi * 0.7 + reading.Rssi * 0.3;
                _senders[args.BluetoothAddress] = new Sender(rssi, reading);
                foreach (var stale in _senders.Where(kv => now - kv.Value.Last.At > AdvertisementMaxAge)
                             .Select(kv => kv.Key).ToList())
                    _senders.Remove(stale);
                var best = _senders.Values.MaxBy(s => s.Rssi)!.Last;

                changed = _reading == null || _reading.Left != best.Left || _reading.Right != best.Right
                    || _reading.ChargingLeft != best.ChargingLeft || _reading.ChargingRight != best.ChargingRight;
                _reading = best;
            }
            if (changed) _wake.Set();
        }
    }

    /// <summary>
    /// Proximity pairing frame (manufacturer data after the company id):
    ///   [0]=0x07 [1]=0x19 [2]=prefix [3,4]=model [5]=status
    ///   [6]=pod levels (nibbles) [7]=charging flags (high) | case level (low) ...
    /// Levels are 0..10 (x10 %), 15 = unknown. Status bit 0x20 tells which
    /// nibble of [6] is the left pod: set = low nibble (as OpenPods reads it).
    /// </summary>
    private static Reading? Parse(byte[] d, short rssi)
    {
        if (d.Length < 8 || d[0] != 0x07 || d[1] != 0x19) return null;

        bool leftLow = (d[5] & 0x20) != 0;
        int hi = d[6] >> 4, lo = d[6] & 0x0F;
        int left = leftLow ? lo : hi;
        int right = leftLow ? hi : lo;
        int flags = d[7] >> 4;
        bool chgLeft = (flags & (leftLow ? 0b01 : 0b10)) != 0;
        bool chgRight = (flags & (leftLow ? 0b10 : 0b01)) != 0;

        static int Pct(int n) => n <= 10 ? n * 10 : -1;
        return new Reading(Pct(left), Pct(right), chgLeft, chgRight, rssi, DateTime.UtcNow);
    }

    private void PublishCurrent()
    {
        string name;
        bool connected;
        Reading? r;
        lock (_gate)
        {
            name = _name;
            connected = _device?.ConnectionStatus == BluetoothConnectionStatus.Connected;
            r = _reading != null && DateTime.UtcNow - _reading.At < AdvertisementMaxAge ? _reading : null;
        }

        int left = connected && r != null ? r.Left : -1;
        int right = connected && r != null ? r.Right : -1;
        _publish(new List<BatteryStatus>
        {
            new("BUDSL", name + " L", left, left >= 0 && r!.ChargingLeft),
            new("BUDSR", name + " R", right, right >= 0 && r!.ChargingRight),
        });
    }
}
