using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace SanaToys.StackChan;

public record Robot(ulong Address, string Name, short Rssi, bool Setup)
{
    public override string ToString() => $"{Name}  ·  {Rssi} dBm" + (Setup ? "  ·  설정 모드" : "");
}

public sealed class BleClient : IDisposable
{
    private BluetoothLEAdvertisementWatcher? watcher;
    private BluetoothLEDevice? device;
    private GattSession? session;
    private readonly List<GattDeviceService> services = [];
    private readonly Dictionary<int, GattCharacteristic> channels = [];
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool ready;

    public bool Connected => ready && device?.ConnectionStatus == BluetoothConnectionStatus.Connected;
    public event Action<Robot>? Discovered;
    public event Action<string>? State;
    public bool Has(int channel) => Connected && channels.ContainsKey(channel);

    public async Task StartScan()
    {
        StopScan();
        var adapter = await BluetoothAdapter.GetDefaultAsync();
        if (adapter is null || !adapter.IsLowEnergySupported)
            throw new InvalidOperationException("사용 가능한 Bluetooth LE 어댑터가 없습니다.");
        var radio = await adapter.GetRadioAsync();
        if (radio is not null && radio.State != Windows.Devices.Radios.RadioState.On)
            throw new InvalidOperationException("Windows에서 Bluetooth를 켜 주세요.");

        watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += OnAdvertisementReceived;
        watcher.Stopped += OnWatcherStopped;
        watcher.Start();
    }

    private void OnAdvertisementReceived(BluetoothLEAdvertisementWatcher sender,
        BluetoothLEAdvertisementReceivedEventArgs e)
    {
        bool setup = e.Advertisement.ServiceUuids.Contains(Protocol.SetupService);
        if (!setup && !e.Advertisement.ServiceUuids.Contains(Protocol.Service) &&
            !e.Advertisement.LocalName.Contains("stack", StringComparison.OrdinalIgnoreCase)) return;
        Discovered?.Invoke(new Robot(e.BluetoothAddress,
            string.IsNullOrWhiteSpace(e.Advertisement.LocalName) ? "StackChan" : e.Advertisement.LocalName,
            e.RawSignalStrengthInDBm, setup));
    }

    private void OnWatcherStopped(BluetoothLEAdvertisementWatcher sender,
        BluetoothLEAdvertisementWatcherStoppedEventArgs e)
    {
        if (e.Error != BluetoothError.Success) State?.Invoke($"검색 오류: {e.Error}");
    }

    public void StopScan()
    {
        if (watcher is null) return;
        watcher.Received -= OnAdvertisementReceived;
        watcher.Stopped -= OnWatcherStopped;
        watcher.Stop();
        watcher = null;
    }

    public async Task Connect(Robot robot)
    {
        await gate.WaitAsync();
        try
        {
            DisconnectCore();
            StopScan();
            device = await BluetoothLEDevice.FromBluetoothAddressAsync(robot.Address)
                ?? throw new InvalidOperationException("기기에 접근할 수 없습니다. DANCE 모드를 확인해 주세요.");
            device.ConnectionStatusChanged += OnConnectionChanged;
            session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId);
            if (session is not null) session.MaintainConnection = true;
            var result = await device.GetGattServicesForUuidAsync(Protocol.Service, BluetoothCacheMode.Uncached);
            if (result.Status != GattCommunicationStatus.Success)
                throw new InvalidOperationException($"서비스 검색 실패: {result.Status}");
            services.AddRange(result.Services);
            foreach (var service in services)
            {
                var characteristics = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
                if (characteristics.Status != GattCommunicationStatus.Success) continue;
                foreach (var characteristic in characteristics.Characteristics)
                    foreach (int channel in new[] { 1, 2, 3, 4 })
                        if (characteristic.Uuid == Protocol.Characteristic(channel) &&
                            characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write))
                            channels[channel] = characteristic;
            }
            if (channels.Count == 0)
                throw new InvalidOperationException("제어 서비스를 찾지 못했습니다. 기기에서 DANCE 앱을 열고 다시 연결해 주세요.");
            ready = true;
            State?.Invoke($"연결됨 · {device.Name}");
        }
        catch { DisconnectCore(); throw; }
        finally { gate.Release(); }
    }

    private void OnConnectionChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus != BluetoothConnectionStatus.Disconnected) return;
        ready = false;
        State?.Invoke("연결 끊김 · 다시 연결해 주세요");
    }

    public async Task Send(int channel, string json)
    {
        await gate.WaitAsync();
        try
        {
            if (!Has(channel)) throw new InvalidOperationException("기기가 연결되지 않았거나 해당 기능을 지원하지 않습니다.");
            int payload = Math.Max(20, (session?.MaxPduSize ?? 23) - 3);
            foreach (var bytes in Protocol.Frames(json, payload))
            {
                using var writer = new DataWriter();
                writer.WriteBytes(bytes);
                var result = await channels[channel].WriteValueWithResultAsync(
                    writer.DetachBuffer(), GattWriteOption.WriteWithResponse);
                if (result.Status == GattCommunicationStatus.Success) continue;
                ready = false;
                State?.Invoke("전송 실패 · 다시 연결해 주세요");
                throw new InvalidOperationException($"Bluetooth 전송 실패: {result.Status}");
            }
        }
        finally { gate.Release(); }
    }

    public async Task Disconnect()
    {
        await gate.WaitAsync();
        try { DisconnectCore(); }
        finally { gate.Release(); }
        State?.Invoke("연결 안 됨");
    }

    private void DisconnectCore()
    {
        ready = false;
        channels.Clear();
        if (device is not null) device.ConnectionStatusChanged -= OnConnectionChanged;
        if (session is not null) { session.MaintainConnection = false; session.Dispose(); session = null; }
        foreach (var service in services) service.Dispose();
        services.Clear();
        device?.Dispose();
        device = null;
    }

    public void Dispose()
    {
        StopScan();
        DisconnectCore();
        gate.Dispose();
    }
}
