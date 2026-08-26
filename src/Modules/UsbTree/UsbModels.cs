using System.Text;

namespace SanaToys.UsbTree;

public enum UsbNodeKind { HostController, RootHub, Hub, Device, Interface, Endpoint }

public sealed class UsbNode
{
    public UsbNodeKind Kind { get; init; }
    public string Name { get; set; } = "USB 장치";
    public string Subtitle { get; set; } = "";
    public string IconText => Kind switch
    {
        UsbNodeKind.HostController => "HC",
        UsbNodeKind.RootHub => "RH",
        UsbNodeKind.Hub => "HUB",
        UsbNodeKind.Interface => "IF",
        UsbNodeKind.Endpoint => "EP",
        _ => "USB",
    };
    public string InstancePath { get; set; } = "";
    public string DriverKey { get; set; } = "";
    public string Driver { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Product { get; set; } = "";
    public string Serial { get; set; } = "";
    public ushort VendorId { get; set; }
    public ushort ProductId { get; set; }
    public int PortNumber { get; set; }
    public string UsbVersion { get; set; } = "";
    public string Speed { get; set; } = "";
    public string Power { get; set; } = "";
    public string DeviceClass { get; set; } = "";
    public string ConnectionStatus { get; set; } = "";
    public bool PowerManagementAvailable { get; set; }
    public bool AllowComputerToTurnOff { get; set; }
    public string PowerManagementInstanceName { get; set; } = "";
    public string RawDescriptors { get; set; } = "";
    public List<UsbProperty> Properties { get; } = [];
    public List<UsbNode> Children { get; } = [];
    public string VidPid => VendorId == 0 && ProductId == 0 ? "" : $"{VendorId:X4}:{ProductId:X4}";
    public string DisplayName => string.IsNullOrWhiteSpace(Subtitle) ? Name : $"{Name}  {Subtitle}";

    public UsbNode Add(string name, object? value)
    {
        string text = value?.ToString() ?? "";
        if (!string.IsNullOrWhiteSpace(text)) Properties.Add(new(name, text));
        return this;
    }

    public string TechnicalText()
    {
        var b = new StringBuilder();
        foreach (UsbProperty p in Properties) b.Append(p.Name).Append(": ").AppendLine(p.Value);
        if (!string.IsNullOrWhiteSpace(RawDescriptors))
            b.AppendLine().AppendLine("[Raw descriptors]").Append(RawDescriptors);
        return b.ToString().TrimEnd();
    }
}

public sealed record UsbProperty(string Name, string Value);

public sealed record UsbSnapshot(IReadOnlyList<UsbNode> Controllers, DateTime CapturedAt, int DeviceCount)
{
    public static UsbSnapshot Empty { get; } = new([], DateTime.Now, 0);
}

public static class UsbTreeFilter
{
    public static IReadOnlyList<UsbNode> Apply(IEnumerable<UsbNode> source, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return source.ToList();
        string q = query.Trim();
        return source.Select(n => CloneMatch(n, q)).Where(n => n is not null).Cast<UsbNode>().ToList();
    }

    static UsbNode? CloneMatch(UsbNode node, string q)
    {
        List<UsbNode> children = node.Children.Select(c => CloneMatch(c, q)).Where(c => c is not null).Cast<UsbNode>().ToList();
        bool own = new[] { node.Name, node.Subtitle, node.InstancePath, node.Driver, node.Manufacturer,
            node.Product, node.Serial, node.VidPid, node.Speed, node.DeviceClass }
            .Any(v => v.Contains(q, StringComparison.OrdinalIgnoreCase));
        if (!own && children.Count == 0) return null;
        var copy = new UsbNode
        {
            Kind=node.Kind, Name=node.Name, Subtitle=node.Subtitle, InstancePath=node.InstancePath,
            DriverKey=node.DriverKey, Driver=node.Driver, Manufacturer=node.Manufacturer, Product=node.Product,
            Serial=node.Serial, VendorId=node.VendorId, ProductId=node.ProductId, PortNumber=node.PortNumber,
            UsbVersion=node.UsbVersion, Speed=node.Speed, Power=node.Power, DeviceClass=node.DeviceClass,
            ConnectionStatus=node.ConnectionStatus, PowerManagementAvailable=node.PowerManagementAvailable,
            AllowComputerToTurnOff=node.AllowComputerToTurnOff,
            PowerManagementInstanceName=node.PowerManagementInstanceName, RawDescriptors=node.RawDescriptors,
        };
        copy.Properties.AddRange(node.Properties); copy.Children.AddRange(children); return copy;
    }
}
