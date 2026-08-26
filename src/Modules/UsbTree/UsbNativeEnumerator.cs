using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SanaToys.UsbTree;

public sealed class UsbNativeEnumerator
{
    const uint DigcfPresent = 0x2, DigcfAllClasses = 0x4, DigcfDeviceInterface = 0x10;
    const uint SpdrpDeviceDesc = 0, SpdrpHardwareId = 1, SpdrpService = 4, SpdrpClass = 7,
        SpdrpClassGuid = 8, SpdrpDriver = 9, SpdrpManufacturer = 11, SpdrpFriendlyName = 12,
        SpdrpLocationInformation = 13, SpdrpPhysicalDeviceObjectName = 14, SpdrpEnumeratorName = 22,
        SpdrpLocationPaths = 35;
    const uint GenericWrite = 0x40000000, FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3;
    const uint IoctlGetRootHubName = 0x220408;
    const uint IoctlGetDescriptorFromNodeConnection = 0x220410;
    const uint IoctlGetNodeConnectionName = 0x220414;
    const uint IoctlGetNodeConnectionDriverKeyName = 0x220420;
    const uint IoctlGetNodeConnectionInformationEx = 0x220448;
    const int ErrorNoMoreItems = 259;
    static readonly Guid HostControllerGuid = new("3ABF6F2D-71C4-462A-8A92-1E6861E6AF27");

    public Task<UsbSnapshot> CaptureAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Capture(cancellationToken), cancellationToken);

    public UsbSnapshot Capture(CancellationToken cancellationToken = default)
    {
        DeviceCatalog catalog = DeviceCatalog.Read();
        IReadOnlyDictionary<string, UsbPowerManagement.Entry> powerCatalog = UsbPowerManagement.ReadCatalog();
        var controllers = new List<UsbNode>();
        int count = 0;
        foreach (DeviceInterface controller in EnumerateInterfaces(HostControllerGuid))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = ControllerNode(controller, powerCatalog);
            controllers.Add(node);
            try
            {
                using SafeFileHandle handle = Open(controller.Path);
                string rootPath = QueryRootHubName(handle);
                if (!string.IsNullOrWhiteSpace(rootPath))
                    node.Children.Add(ReadHub(rootPath, true, catalog, powerCatalog, cancellationToken,
                        ref count, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
            }
            catch (Exception ex)
            {
                node.Add("Topology error", ex.Message);
            }
        }
        return new(controllers, DateTime.Now, count);
    }

    static UsbNode ControllerNode(DeviceInterface item,
        IReadOnlyDictionary<string, UsbPowerManagement.Entry> powerCatalog)
    {
        DeviceMeta m = item.Meta;
        var node = new UsbNode
        {
            Kind=UsbNodeKind.HostController,
            Name=First(m.FriendlyName, m.Description, "USB Host Controller").Split(';')[0],
            Subtitle=m.Service,
            InstancePath=m.InstanceId,
            DriverKey=m.DriverKey,
            Driver=m.Service,
            Manufacturer=m.Manufacturer,
        };
        ApplyPowerSetting(node, powerCatalog);
        return AddMeta(node, m).Add("Device interface", item.Path);
    }

    static UsbNode ReadHub(string hubPath, bool root, DeviceCatalog catalog,
        IReadOnlyDictionary<string, UsbPowerManagement.Entry> powerCatalog,
        CancellationToken token, ref int count, HashSet<string> visited)
    {
        string normalized = NormalizeDevicePath(hubPath);
        string instanceId = InstanceIdFromDevicePath(hubPath);
        var hub = new UsbNode { Kind=root ? UsbNodeKind.RootHub : UsbNodeKind.Hub,
            Name=root ? "USB Root Hub" : "USB Hub", InstancePath=instanceId };
        hub.Add("Hub device path", hubPath);
        ApplyPowerSetting(hub, powerCatalog);
        if (!visited.Add(normalized)) return hub.Add("Topology", "순환 참조 감지");
        try
        {
            using SafeFileHandle handle = Open(normalized);
            int emptyRun = 0;
            for (int port = 1; port <= 127; port++)
            {
                token.ThrowIfCancellationRequested();
                ConnectionInfo? info = QueryConnection(handle, port);
                if (info is null)
                {
                    if (++emptyRun >= 8 && port > 8) break;
                    continue;
                }
                emptyRun = 0;
                if (info.Value.Status == 0) continue;
                count++;
                UsbNode device = CreateDevice(handle, port, info.Value, catalog, powerCatalog);
                hub.Children.Add(device);
                if (info.Value.IsHub)
                {
                    string childName = QueryName(handle, IoctlGetNodeConnectionName, port);
                    if (!string.IsNullOrWhiteSpace(childName))
                    {
                        UsbNode childHub = ReadHub(childName, false, catalog, powerCatalog, token, ref count, visited);
                        childHub.Name = device.Name;
                        childHub.Subtitle = device.Subtitle;
                        childHub.PortNumber = port;
                        childHub.VendorId = device.VendorId; childHub.ProductId = device.ProductId;
                        childHub.InstancePath = device.InstancePath;
                        childHub.DriverKey = device.DriverKey;
                        childHub.Driver = device.Driver;
                        childHub.Manufacturer = device.Manufacturer;
                        childHub.Product = device.Product;
                        childHub.Serial = device.Serial;
                        childHub.UsbVersion = device.UsbVersion;
                        childHub.Speed = device.Speed;
                        childHub.Power = device.Power;
                        childHub.DeviceClass = device.DeviceClass;
                        childHub.ConnectionStatus = device.ConnectionStatus;
                        childHub.PowerManagementAvailable = device.PowerManagementAvailable;
                        childHub.AllowComputerToTurnOff = device.AllowComputerToTurnOff;
                        childHub.PowerManagementInstanceName = device.PowerManagementInstanceName;
                        childHub.Properties.InsertRange(0, device.Properties);
                        childHub.RawDescriptors = device.RawDescriptors;
                        hub.Children[^1] = childHub;
                    }
                }
            }
        }
        catch (Exception ex) { hub.Add("Hub access error", ex.Message); }
        hub.Subtitle = $"{hub.Children.Count} connected";
        return hub;
    }

    static UsbNode CreateDevice(SafeFileHandle hub, int port, ConnectionInfo info, DeviceCatalog catalog,
        IReadOnlyDictionary<string, UsbPowerManagement.Entry> powerCatalog)
    {
        string driverKey = QueryName(hub, IoctlGetNodeConnectionDriverKeyName, port);
        DeviceMeta meta = catalog.ByDriverKey.TryGetValue(driverKey, out DeviceMeta? found) ? found : new();
        byte[] config = QueryConfigurationDescriptor(hub, port);
        UsbDeviceDescriptor d = info.Descriptor;
        string manufacturer = ReadStringDescriptor(hub, port, d.ManufacturerIndex);
        string product = ReadStringDescriptor(hub, port, d.ProductIndex);
        string serial = ReadStringDescriptor(hub, port, d.SerialIndex);
        manufacturer = First(manufacturer, meta.Manufacturer);
        product = First(product, meta.FriendlyName, meta.Description, $"USB Device {d.VendorId:X4}:{d.ProductId:X4}");
        serial = First(serial, SerialFromInstance(meta.InstanceId));
        var node = new UsbNode
        {
            Kind=info.IsHub ? UsbNodeKind.Hub : UsbNodeKind.Device,
            Name=product,
            Subtitle=$"{d.VendorId:X4}:{d.ProductId:X4} · Port {port}",
            InstancePath=meta.InstanceId,
            DriverKey=driverKey,
            Driver=meta.Service,
            Manufacturer=manufacturer,
            Product=product,
            Serial=serial,
            VendorId=d.VendorId,
            ProductId=d.ProductId,
            PortNumber=port,
            UsbVersion=Bcd(d.BcdUsb),
            Speed=SpeedName(info.Speed),
            DeviceClass=ClassName(d.DeviceClass, d.DeviceSubClass, d.DeviceProtocol),
            ConnectionStatus=StatusName(info.Status),
        };
        ApplyPowerSetting(node, powerCatalog);
        AddMeta(node, meta)
            .Add("Port", port).Add("Connection status", node.ConnectionStatus).Add("USB version", node.UsbVersion)
            .Add("Speed", node.Speed).Add("VID:PID", node.VidPid).Add("bcdDevice", Bcd(d.BcdDevice))
            .Add("Device class", node.DeviceClass).Add("Max packet size EP0", d.MaxPacketSize0)
            .Add("Configurations", d.NumConfigurations).Add("Manufacturer", manufacturer)
            .Add("Product", product).Add("Serial", serial).Add("Driver key", driverKey)
            .Add("Device address", info.DeviceAddress).Add("Open pipes", info.OpenPipes);
        var raw = new StringBuilder();
        raw.AppendLine("DEVICE DESCRIPTOR").AppendLine(DescriptorParser.DescribeDevice(d));
        if (config.Length > 0)
        {
            DescriptorParser.ParseConfiguration(config, node.Children, node, raw);
            node.RawDescriptors = raw.ToString().TrimEnd();
        }
        else node.RawDescriptors = raw.ToString().TrimEnd();
        return node;
    }

    static UsbNode AddMeta(UsbNode n, DeviceMeta m) => n
        .Add("Device instance path", m.InstanceId).Add("Description", m.Description)
        .Add("Friendly name", m.FriendlyName).Add("Manufacturer", m.Manufacturer)
        .Add("Driver service", m.Service).Add("Driver description", m.DriverDescription).Add("Driver version", m.DriverVersion)
        .Add("Driver provider", m.DriverProvider).Add("Driver date", m.DriverDate).Add("INF", m.InfPath).Add("INF section", m.InfSection)
        .Add("Driver key", m.DriverKey).Add("Class", m.Class)
        .Add("Class GUID", m.ClassGuid).Add("Hardware IDs", m.HardwareId)
        .Add("Location", m.Location).Add("Location paths", m.LocationPaths)
        .Add("PDO name", m.PdoName).Add("Enumerator", m.Enumerator);

    static void ApplyPowerSetting(UsbNode node,
        IReadOnlyDictionary<string, UsbPowerManagement.Entry> powerCatalog)
    {
        string key = UsbPowerManagement.NormalizeInstanceId(node.InstancePath);
        if (string.IsNullOrWhiteSpace(key) || !powerCatalog.TryGetValue(key, out var entry)) return;
        node.PowerManagementAvailable = true;
        node.AllowComputerToTurnOff = entry.Enabled;
        node.PowerManagementInstanceName = entry.InstanceName;
        node.Add("Allow computer to turn off", entry.Enabled ? "Enabled" : "Disabled");
    }

    static HubInfo QueryHubInfo(SafeFileHandle hub)
    {
        byte[] data = new byte[512];
        if (!DeviceIoControl(hub, IoctlGetRootHubName, data, data.Length, data, data.Length, out _, IntPtr.Zero))
            return new HubInfo(127, 0, 0, 0);
        int ports = data[6];
        return new HubInfo(ports is > 0 and <= 127 ? ports : 127, BitConverter.ToUInt16(data, 7), data[9], data[10]);
    }
    static ConnectionInfo? QueryConnection(SafeFileHandle hub, int port)
    {
        byte[] data = new byte[64]; BitConverter.GetBytes(port).CopyTo(data, 0);
        if (!DeviceIoControl(hub, IoctlGetNodeConnectionInformationEx, data, data.Length, data, data.Length, out _, IntPtr.Zero))
        {
            int e = Marshal.GetLastWin32Error();
            if (e is 87 or 31) return null;
            return null;
        }
        var d = new UsbDeviceDescriptor(data.AsSpan(4, 18));
        return new(port, d, data[23], data[24] != 0, BitConverter.ToUInt16(data, 25),
            BitConverter.ToUInt32(data, 27), BitConverter.ToInt32(data, 31));
    }

    static byte[] QueryConfigurationDescriptor(SafeFileHandle hub, int port)
    {
        byte[] data = new byte[8192];
        BitConverter.GetBytes(port).CopyTo(data, 0);
        data[4] = 0x80; data[5] = 0x06;
        BitConverter.GetBytes((ushort)(2 << 8)).CopyTo(data, 6);
        BitConverter.GetBytes((ushort)0).CopyTo(data, 8);
        BitConverter.GetBytes((ushort)(data.Length - 12)).CopyTo(data, 10);
        if (!DeviceIoControl(hub, IoctlGetDescriptorFromNodeConnection, data, data.Length, data, data.Length, out uint got, IntPtr.Zero) || got <= 12)
            return [];
        int length = Math.Min((int)got - 12, BitConverter.ToUInt16(data, 14));
        return data.AsSpan(12, Math.Max(0, length)).ToArray();
    }

    static string ReadStringDescriptor(SafeFileHandle hub, int port, byte index)
    {
        if (index == 0) return "";
        foreach (ushort lang in new ushort[] { 0x0409, 0 })
        {
            byte[] data = new byte[512]; BitConverter.GetBytes(port).CopyTo(data, 0);
            data[4]=0x80; data[5]=0x06; BitConverter.GetBytes((ushort)((3 << 8)|index)).CopyTo(data,6);
            BitConverter.GetBytes(lang).CopyTo(data,8); BitConverter.GetBytes((ushort)500).CopyTo(data,10);
            if (DeviceIoControl(hub, IoctlGetDescriptorFromNodeConnection, data, data.Length, data, data.Length, out uint got, IntPtr.Zero) && got > 14)
            {
                int len=Math.Min(data[12], (byte)Math.Min(255, got-12));
                if (len >= 2) return Encoding.Unicode.GetString(data,14,len-2).TrimEnd('\0');
            }
        }
        return "";
    }

    static string QueryRootHubName(SafeFileHandle handle)
    {
        byte[] data = new byte[4096];
        if (!DeviceIoControl(handle, IoctlGetRootHubName, data, data.Length, data, data.Length, out uint got, IntPtr.Zero) || got < 6) return "";
        int declared = (int)Math.Min(BitConverter.ToUInt32(data, 0), got);
        return Encoding.Unicode.GetString(data, 4, Math.Max(0, declared - 4)).TrimEnd('\0');
    }
    static string QueryName(SafeFileHandle handle, uint ioctl, int index)
    {
        byte[] data = new byte[4096]; BitConverter.GetBytes(index).CopyTo(data,0);
        if (!DeviceIoControl(handle,ioctl,data,data.Length,data,data.Length,out uint got,IntPtr.Zero) || got < 6) return "";
        int declared=(int)Math.Min(BitConverter.ToUInt32(data,4), got-4);
        return Encoding.Unicode.GetString(data,8,Math.Max(0,declared-4)).TrimEnd('\0');
    }

    static SafeFileHandle Open(string path)
    {
        SafeFileHandle h=CreateFile(path,GenericWrite,FileShareRead|FileShareWrite,IntPtr.Zero,OpenExisting,0,IntPtr.Zero);
        if(h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"장치 열기 실패: {path}");
        return h;
    }

    static string NormalizeDevicePath(string name) => name.StartsWith("\\\\?\\",StringComparison.Ordinal) ? name : "\\\\.\\"+name.TrimStart('\\');
    static string InstanceIdFromDevicePath(string path)
    {
        string value = path;
        if (value.StartsWith("\\\\?\\", StringComparison.Ordinal) || value.StartsWith("\\\\.\\", StringComparison.Ordinal))
            value = value[4..];
        string[] parts = value.Split('#');
        if (parts.Length < 2) return path;
        string device = parts[0];
        if (!device.Equals("USB", StringComparison.OrdinalIgnoreCase)) device = "USB\\" + device;
        else if (parts.Length >= 3) return $"USB\\{parts[1]}\\{parts[2]}";
        return $"{device}\\{parts[1]}";
    }
    static string First(params string?[] values) => values.FirstOrDefault(v=>!string.IsNullOrWhiteSpace(v)) ?? "";
    static string SerialFromInstance(string instance) { int p=instance.LastIndexOf('\\'); return p>=0 ? instance[(p+1)..] : ""; }
    static string Bcd(ushort value)=>$"{value>>8:X}.{value&0xFF:X2}";
    static string SpeedName(byte s)=>s switch {0=>"Low Speed (1.5 Mb/s)",1=>"Full Speed (12 Mb/s)",2=>"High Speed (480 Mb/s)",3=>"SuperSpeed (5 Gb/s)",4=>"SuperSpeedPlus",_=>$"Unknown ({s})"};
    static string StatusName(int s)=>s switch {0=>"No device",1=>"Connected",2=>"Failed enumeration",3=>"General failure",4=>"Overcurrent",5=>"Not enough power",6=>"Not enough bandwidth",7=>"Hub nested too deeply",8=>"Legacy hub",_=>$"Status {s}"};
    static string ClassName(byte c,byte s,byte p)=>$"0x{c:X2} / 0x{s:X2} / 0x{p:X2}";

    static IEnumerable<DeviceInterface> EnumerateInterfaces(Guid guid)
    {
        IntPtr set=SetupDiGetClassDevs(ref guid,null,IntPtr.Zero,DigcfPresent|DigcfDeviceInterface);
        if(set==new IntPtr(-1)) yield break;
        try
        {
            for(uint i=0;;i++)
            {
                var iface=new SP_DEVICE_INTERFACE_DATA{cbSize=Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()};
                if(!SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref guid,i,ref iface)) { if(Marshal.GetLastWin32Error()==ErrorNoMoreItems) break; continue; }
                var dev=new SP_DEVINFO_DATA{cbSize=Marshal.SizeOf<SP_DEVINFO_DATA>()};
                SetupDiGetDeviceInterfaceDetail(set,ref iface,IntPtr.Zero,0,out uint needed,ref dev);
                IntPtr mem=Marshal.AllocHGlobal((int)needed);
                try
                {
                    Marshal.WriteInt32(mem,IntPtr.Size==8?8:6);
                    if(!SetupDiGetDeviceInterfaceDetail(set,ref iface,mem,needed,out _,ref dev)) continue;
                    string path=Marshal.PtrToStringUni(mem+4)??"";
                    yield return new(path,DeviceMeta.From(set,dev));
                }
                finally{Marshal.FreeHGlobal(mem);}
            }
        }
        finally{SetupDiDestroyDeviceInfoList(set);}
    }

    sealed class DeviceCatalog
    {
        public Dictionary<string,DeviceMeta> ByDriverKey {get;}=new(StringComparer.OrdinalIgnoreCase);
        public static DeviceCatalog Read()
        {
            var c=new DeviceCatalog(); Guid empty=Guid.Empty;
            IntPtr set=SetupDiGetClassDevs(ref empty,"USB",IntPtr.Zero,DigcfPresent|DigcfAllClasses);
            if(set==new IntPtr(-1)) return c;
            try
            {
                for(uint i=0;;i++)
                {
                    var d=new SP_DEVINFO_DATA{cbSize=Marshal.SizeOf<SP_DEVINFO_DATA>()};
                    if(!SetupDiEnumDeviceInfo(set,i,ref d)){if(Marshal.GetLastWin32Error()==ErrorNoMoreItems)break;continue;}
                    DeviceMeta m=DeviceMeta.From(set,d); if(!string.IsNullOrWhiteSpace(m.DriverKey))c.ByDriverKey[m.DriverKey]=m;
                }
            }
            finally{SetupDiDestroyDeviceInfoList(set);} return c;
        }
    }

    sealed record DeviceInterface(string Path,DeviceMeta Meta);
    sealed class DeviceMeta
    {
        public string InstanceId="",Description="",FriendlyName="",Manufacturer="",Service="",Class="",ClassGuid="",DriverKey="",HardwareId="",Location="",LocationPaths="",PdoName="",Enumerator="";
        public string DriverDescription="",DriverVersion="",DriverProvider="",DriverDate="",InfPath="",InfSection="";
        public static DeviceMeta From(IntPtr set,SP_DEVINFO_DATA d)
        {
            var meta = new DeviceMeta
            {
                InstanceId=GetInstanceId(set,d),Description=Prop(set,d,SpdrpDeviceDesc),FriendlyName=Prop(set,d,SpdrpFriendlyName),
                Manufacturer=Prop(set,d,SpdrpManufacturer),Service=Prop(set,d,SpdrpService),Class=Prop(set,d,SpdrpClass),
                ClassGuid=Prop(set,d,SpdrpClassGuid),DriverKey=Prop(set,d,SpdrpDriver),HardwareId=Prop(set,d,SpdrpHardwareId),
                Location=Prop(set,d,SpdrpLocationInformation),LocationPaths=Prop(set,d,SpdrpLocationPaths),
                PdoName=Prop(set,d,SpdrpPhysicalDeviceObjectName),Enumerator=Prop(set,d,SpdrpEnumeratorName),
            };
            meta.ReadDriverRegistry();
            return meta;
        }
        void ReadDriverRegistry()
        {
            if (string.IsNullOrWhiteSpace(DriverKey)) return;
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + DriverKey);
            if (key is null) return;
            DriverDescription = key.GetValue("DriverDesc")?.ToString() ?? "";
            DriverVersion = key.GetValue("DriverVersion")?.ToString() ?? "";
            DriverProvider = key.GetValue("ProviderName")?.ToString() ?? "";
            DriverDate = key.GetValue("DriverDate")?.ToString() ?? "";
            InfPath = key.GetValue("InfPath")?.ToString() ?? "";
            InfSection = key.GetValue("InfSection")?.ToString() ?? "";
        }
        static string Prop(IntPtr set, SP_DEVINFO_DATA d, uint p)
        {
            const uint RegSz = 1, RegExpandSz = 2, RegMultiSz = 7;
            byte[] buffer = new byte[8192];
            if (!SetupDiGetDeviceRegistryProperty(set, ref d, p, out uint type,
                    buffer, (uint)buffer.Length, out uint needed)) return "";
            if (type is not (RegSz or RegExpandSz or RegMultiSz) || needed < 2) return "";

            int bytes = Math.Min((int)needed, buffer.Length) & ~1;
            string raw = Encoding.Unicode.GetString(buffer, 0, bytes);
            string[] values = raw.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (values.Length == 0) return "";
            return type == RegMultiSz
                ? string.Join(Environment.NewLine, values.Distinct(StringComparer.OrdinalIgnoreCase))
                : values[0];
        }
        static string GetInstanceId(IntPtr set,SP_DEVINFO_DATA d){var b=new StringBuilder(1024);return SetupDiGetDeviceInstanceId(set,ref d,b,b.Capacity,out _)?b.ToString():"";}
    }
    readonly record struct HubInfo(int PortCount, ushort Characteristics, byte PowerOnDelay, byte ControllerCurrent);
    readonly record struct ConnectionInfo(int Port,UsbDeviceDescriptor Descriptor,byte Speed,bool IsHub,ushort DeviceAddress,uint OpenPipes,int Status);
    public readonly record struct UsbDeviceDescriptor(byte Length,byte DescriptorType,ushort BcdUsb,byte DeviceClass,byte DeviceSubClass,byte DeviceProtocol,byte MaxPacketSize0,ushort VendorId,ushort ProductId,ushort BcdDevice,byte ManufacturerIndex,byte ProductIndex,byte SerialIndex,byte NumConfigurations)
    {
        public UsbDeviceDescriptor(ReadOnlySpan<byte>b):this(b[0],b[1],BitConverter.ToUInt16(b[2..4]),b[4],b[5],b[6],b[7],BitConverter.ToUInt16(b[8..10]),BitConverter.ToUInt16(b[10..12]),BitConverter.ToUInt16(b[12..14]),b[14],b[15],b[16],b[17]){}
    }

    [StructLayout(LayoutKind.Sequential)] struct SP_DEVINFO_DATA{public int cbSize;public Guid ClassGuid;public uint DevInst;public IntPtr Reserved;}
    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA{public int cbSize;public Guid InterfaceClassGuid;public uint Flags;public IntPtr Reserved;}
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr SetupDiGetClassDevs(ref Guid g,string? e,IntPtr h,uint f);
    [DllImport("setupapi.dll",SetLastError=true)]static extern bool SetupDiEnumDeviceInterfaces(IntPtr s,IntPtr d,ref Guid g,uint i,ref SP_DEVICE_INTERFACE_DATA x);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s,ref SP_DEVICE_INTERFACE_DATA i,IntPtr detail,uint size,out uint needed,ref SP_DEVINFO_DATA d);
    [DllImport("setupapi.dll",SetLastError=true)]static extern bool SetupDiEnumDeviceInfo(IntPtr s,uint i,ref SP_DEVINFO_DATA d);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool SetupDiGetDeviceRegistryProperty(IntPtr s,ref SP_DEVINFO_DATA d,uint p,out uint type,byte[] b,uint n,out uint needed);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool SetupDiGetDeviceInstanceId(IntPtr s,ref SP_DEVINFO_DATA d,StringBuilder b,int n,out int needed);
    [DllImport("setupapi.dll")]static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFile(string n,uint a,uint share,IntPtr sec,uint create,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool DeviceIoControl(SafeFileHandle h,uint code,byte[] input,int inSize,byte[] output,int outSize,out uint got,IntPtr overlapped);
}
