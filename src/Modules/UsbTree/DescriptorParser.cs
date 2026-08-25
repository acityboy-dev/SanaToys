using System.Text;
using static SanaToys.UsbTree.UsbNativeEnumerator;

namespace SanaToys.UsbTree;

public static class DescriptorParser
{
    public static string DescribeDevice(UsbDeviceDescriptor d) =>
        $"bLength                 {d.Length}\n"+
        $"bDescriptorType         0x{d.DescriptorType:X2} (Device)\n"+
        $"bcdUSB                  {d.BcdUsb >> 8:X}.{d.BcdUsb & 0xff:X2}\n"+
        $"bDeviceClass            0x{d.DeviceClass:X2}\n"+
        $"bDeviceSubClass         0x{d.DeviceSubClass:X2}\n"+
        $"bDeviceProtocol         0x{d.DeviceProtocol:X2}\n"+
        $"bMaxPacketSize0         {d.MaxPacketSize0}\n"+
        $"idVendor                0x{d.VendorId:X4}\n"+
        $"idProduct               0x{d.ProductId:X4}\n"+
        $"bcdDevice               {d.BcdDevice >> 8:X}.{d.BcdDevice & 0xff:X2}\n"+
        $"iManufacturer           {d.ManufacturerIndex}\n"+
        $"iProduct                {d.ProductIndex}\n"+
        $"iSerialNumber           {d.SerialIndex}\n"+
        $"bNumConfigurations      {d.NumConfigurations}";

    public static void ParseConfiguration(byte[] bytes, List<UsbNode> children, UsbNode device, StringBuilder raw)
    {
        UsbNode? currentInterface = null;
        int offset = 0;
        while (offset + 2 <= bytes.Length)
        {
            int length = bytes[offset]; int type = bytes[offset + 1];
            if (length < 2 || offset + length > bytes.Length) break;
            ReadOnlySpan<byte> d = bytes.AsSpan(offset, length);
            string hex = Hex(d);
            switch (type)
            {
                case 2 when length >= 9:
                    ushort total = BitConverter.ToUInt16(d[2..4]);
                    int interfaces = d[4], configValue = d[5], attributes = d[7], maxPowerMa = d[8] * 2;
                    device.Power = $"{maxPowerMa} mA";
                    device.Add("Configuration value", configValue).Add("Interfaces", interfaces)
                        .Add("Attributes", $"0x{attributes:X2} ({Attributes(attributes)})")
                        .Add("Max power", $"{maxPowerMa} mA").Add("Total descriptor length", total);
                    raw.AppendLine().AppendLine("CONFIGURATION DESCRIPTOR")
                        .AppendLine($"bLength                 {length}\nbDescriptorType         0x02\nwTotalLength            {total}\nbNumInterfaces          {interfaces}\nbConfigurationValue     {configValue}\niConfiguration          {d[6]}\nbmAttributes            0x{attributes:X2} ({Attributes(attributes)})\nbMaxPower               {maxPowerMa} mA")
                        .AppendLine($"Raw                     {hex}");
                    break;
                case 4 when length >= 9:
                    currentInterface = new UsbNode
                    {
                        Kind=UsbNodeKind.Interface,
                        Name=$"Interface {d[2]}",
                        Subtitle=$"Alt {d[3]} · {ClassText(d[5],d[6],d[7])}",
                        DeviceClass=ClassText(d[5],d[6],d[7]),
                        RawDescriptors=$"INTERFACE DESCRIPTOR\n{hex}",
                    };
                    currentInterface.Add("Interface number", d[2]).Add("Alternate setting", d[3])
                        .Add("Endpoints", d[4]).Add("Class", $"0x{d[5]:X2}").Add("Subclass", $"0x{d[6]:X2}")
                        .Add("Protocol", $"0x{d[7]:X2}").Add("String index", d[8]).Add("Raw", hex);
                    children.Add(currentInterface);
                    raw.AppendLine().AppendLine($"INTERFACE DESCRIPTOR [{d[2]}:{d[3]}]")
                        .AppendLine(currentInterface.TechnicalText());
                    break;
                case 5 when length >= 7:
                    byte address=d[2], epAttributes=d[3]; ushort packet=BitConverter.ToUInt16(d[4..6]); byte interval=d[6];
                    var endpoint=new UsbNode
                    {
                        Kind=UsbNodeKind.Endpoint,
                        Name=$"Endpoint 0x{address:X2}",
                        Subtitle=$"{((address & 0x80) != 0?"IN":"OUT")} · {TransferType(epAttributes)} · {packet} bytes",
                        RawDescriptors=$"ENDPOINT DESCRIPTOR\n{hex}",
                    };
                    endpoint.Add("Address",$"0x{address:X2}").Add("Direction",(address & 0x80) != 0?"IN":"OUT")
                        .Add("Transfer type",TransferType(epAttributes)).Add("Attributes",$"0x{epAttributes:X2}")
                        .Add("Max packet size",packet).Add("Interval",interval).Add("Raw",hex);
                    (currentInterface?.Children ?? children).Add(endpoint);
                    raw.AppendLine().AppendLine($"ENDPOINT DESCRIPTOR [0x{address:X2}]").AppendLine(endpoint.TechnicalText());
                    break;
                case 0x21:
                    string hid=DescribeHid(d);
                    if(currentInterface is not null)
                    {
                        currentInterface.Add("HID descriptor", hid.Replace("\n", "; "));
                        currentInterface.RawDescriptors += $"\n\nHID DESCRIPTOR\n{hid}\nRaw {hex}";
                    }
                    raw.AppendLine().AppendLine("HID DESCRIPTOR").AppendLine(hid).AppendLine($"Raw                     {hex}");
                    break;
                default:
                    string label=type switch {0x0B=>"INTERFACE ASSOCIATION",0x24=>"CLASS-SPECIFIC INTERFACE",0x25=>"CLASS-SPECIFIC ENDPOINT",0x30=>"SUPERSPEED ENDPOINT COMPANION",_=>$"DESCRIPTOR 0x{type:X2}"};
                    currentInterface?.Add(label,hex);
                    raw.AppendLine().AppendLine(label).AppendLine($"Length                  {length}").AppendLine($"Raw                     {hex}");
                    break;
            }
            offset += length;
        }
        device.RawDescriptors = raw.ToString().TrimEnd();
    }

    static string DescribeHid(ReadOnlySpan<byte>d)
    {
        var b=new StringBuilder(); b.AppendLine($"bLength                 {d[0]}").AppendLine("bDescriptorType         0x21 (HID)");
        if(d.Length>=6)b.AppendLine($"bcdHID                  {d[3]:X}.{d[2]:X2}").AppendLine($"bCountryCode            {d[4]}").AppendLine($"bNumDescriptors         {d[5]}");
        for(int i=6;i+2<d.Length;i+=3)b.AppendLine($"Descriptor              type 0x{d[i]:X2}, length {BitConverter.ToUInt16(d[(i+1)..(i+3)])}");
        return b.ToString().TrimEnd();
    }
    static string Hex(ReadOnlySpan<byte>d)=>string.Join(" ",d.ToArray().Select(b=>$"{b:X2}"));
    static string Attributes(int a)=>$"{((a&0x40)!=0?"Self-powered":"Bus-powered")}{((a&0x20)!=0?", Remote wakeup":"")}";
    static string TransferType(byte a)=>(a&3) switch{0=>"Control",1=>"Isochronous",2=>"Bulk",_=>"Interrupt"};
    static string ClassText(byte c,byte s,byte p)=>c switch{0x01=>"Audio",0x02=>"Communications",0x03=>"HID",0x08=>"Mass Storage",0x09=>"Hub",0x0A=>"CDC Data",0x0E=>"Video",0xE0=>"Wireless",0xEF=>"Miscellaneous / Composite",0xFF=>"Vendor-specific",_=>$"Class 0x{c:X2}"}+$" (sub 0x{s:X2}, proto 0x{p:X2})";
}
