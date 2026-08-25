using System.ComponentModel;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SanaToys.OpenRgbKnob;

/// <summary>Controls the live RGBEffect::Brightness fields in the locally installed Effects DLL.</summary>
internal sealed class EffectsBrightnessClient
{
    const string PluginName = "OpenRGBEffectsPlugin.dll";
    const string SupportedSha256 = "ECEDABE7B6795F6D310D6027023A5A64A80C6C6925A2B25E2598C27FAAE6117F";
    const int BrightnessOffset = 0x124;
    const int EffectEnabledOffset = 0x123;
    const int EffectPageVtableRva = 0x126910;
    const int EffectPointerOffset = 0x38;
    const uint Access = 0x0008 | 0x0010 | 0x0020 | 0x0400;
    const uint MemCommit = 0x1000;
    const uint PageGuard = 0x100;
    const uint PageNoAccess = 0x01;
    static readonly ConcurrentDictionary<string, PluginLayout> LayoutCache = new(StringComparer.OrdinalIgnoreCase);
    readonly object _cacheLock = new();
    int _cachedPid;
    long _cachedModuleBase;
    List<EffectObject>? _cachedEffects;

    public EffectsState Read() => WithPlugin((h, p, m, layout) =>
    {
        var effects = GetEffects(h, p.Id, m.BaseAddress, layout.Vtables);
        var active = effects.Where(e => e.Enabled).ToArray();
        if (active.Length == 0) throw new InvalidOperationException("실행 중인 Effects 효과가 없습니다.");
        int brightness = (int)Math.Round(active.Average(e => e.Brightness));
        return new EffectsState(p.Id, brightness, active.Length, string.Join(", ", active.Select(e => e.ClassName).Distinct()), m.FileVersionInfo.FileVersion ?? "unknown");
    });

    public EffectsState SetBrightness(int percent) => WithPlugin((h, p, m, layout) =>
    {
        var effects = GetEffects(h, p.Id, m.BaseAddress, layout.Vtables);
        var active = effects.Where(e => e.Enabled).ToArray();
        if (active.Length == 0) throw new InvalidOperationException("실행 중인 Effects 효과가 없습니다.");
        int value = Math.Clamp(percent, 0, 100);
        byte[] bytes = BitConverter.GetBytes((float)value);
        foreach (var effect in active)
            WriteExact(h, effect.Address + BrightnessOffset, bytes);
        // Keep the default for effects created after this key press in sync as well.
        WriteExact(h, m.BaseAddress + layout.GlobalBrightnessRva, BitConverter.GetBytes(value));
        return new EffectsState(p.Id, value, active.Length, string.Join(", ", active.Select(e => e.ClassName).Distinct()), m.FileVersionInfo.FileVersion ?? "unknown");
    });

    T WithPlugin<T>(Func<IntPtr, Process, ProcessModule, PluginLayout, T> action)
    {
        Exception? last = null;
        foreach (Process process in Process.GetProcessesByName("OpenRGB").OrderBy(SafeStartTime))
        {
            try
            {
                using (process)
                {
                    var module = process.Modules.Cast<ProcessModule>().FirstOrDefault(m => string.Equals(m.ModuleName, PluginName, StringComparison.OrdinalIgnoreCase));
                    if (module is null || string.IsNullOrWhiteSpace(module.FileName)) continue;
                    var layout = AnalyzePlugin(module.FileName);
                    IntPtr handle = OpenProcess(Access, false, process.Id);
                    if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenRGB 프로세스를 열지 못했습니다.");
                    try { return action(handle, process, module, layout); }
                    finally { CloseHandle(handle); }
                }
            }
            catch (Exception ex) { last = ex; }
        }
        throw last ?? new InvalidOperationException("Effects 플러그인이 로드된 OpenRGB를 찾지 못했습니다.");
    }

    static PluginLayout AnalyzePlugin(string path)
    {
        byte[] image = File.ReadAllBytes(path);
        string hash = Convert.ToHexString(SHA256.HashData(image));
        if (!hash.Equals(SupportedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("검증되지 않은 Effects DLL 버전입니다. 메모리 기록을 중단했습니다.");
        var pe = new PeImage(image);
        var byClass = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var section in pe.Sections)
        {
            int end = section.RawOffset + section.RawSize - 8;
            for (int offset = section.RawOffset; offset <= end; offset += 8)
            {
                ulong pointer = BitConverter.ToUInt64(image, offset);
                if (pointer < pe.ImageBase || pointer >= pe.ImageBase + (ulong)pe.ImageSize) continue;
                int colRva = checked((int)(pointer - pe.ImageBase));
                if (!TryGetDerivedClass(pe, colRva, out string? className)) continue;
                int vtableRva = section.VirtualAddress + offset - section.RawOffset + 8;
                if (!byClass.TryGetValue(className!, out int old) || vtableRva < old) byClass[className!] = vtableRva;
            }
        }
        if (byClass.Count < 20) throw new InvalidDataException("RGBEffect RTTI 검증에 실패했습니다.");
        int signatureOffset = FindUnique(image, [60,0,0,0,100,0,0,0,60,0,0,0,0,0,0,0,0,0,0,0,1,0,0,0]);
        int globalBrightnessRva = pe.FileOffsetToRva(signatureOffset + 4);
        return new PluginLayout(byClass.ToDictionary(kv => kv.Value, kv => kv.Key), globalBrightnessRva);
    }

    static bool TryGetDerivedClass(PeImage pe, int colRva, out string? className)
    {
        className = null;
        try
        {
            if (pe.U32(colRva) != 1 || pe.U32(colRva + 20) != colRva) return false;
            string own = pe.TypeName(pe.U32(colRva + 12));
            if (own == ".?AVRGBEffect@@" || own.Contains("$_Func_", StringComparison.Ordinal)) return false;
            int hierarchy = pe.U32(colRva + 16);
            int count = pe.U32(hierarchy + 8);
            if (count is < 2 or > 32) return false;
            int array = pe.U32(hierarchy + 12);
            for (int i = 0; i < count; i++)
            {
                int baseDescriptor = pe.U32(array + i * 4);
                if (pe.TypeName(pe.U32(baseDescriptor)) == ".?AVRGBEffect@@") { className = own; return true; }
            }
        }
        catch { }
        return false;
    }

    List<EffectObject> GetEffects(IntPtr handle, int pid, IntPtr moduleBase, Dictionary<int, string> vtableRvas)
    {
        lock (_cacheLock)
        {
            if (_cachedEffects is not null && _cachedPid == pid && _cachedModuleBase == moduleBase.ToInt64())
            {
                var refreshed = new List<EffectObject>(_cachedEffects.Count);
                var runtimeVtables = vtableRvas.ToDictionary(kv => unchecked((ulong)(moduleBase.ToInt64() + kv.Key)), kv => kv.Value);
                bool valid = true;
                foreach (var old in _cachedEffects)
                {
                    try
                    {
                        byte[] obj = ReadExact(handle, old.Address, 0x130);
                        if (!runtimeVtables.TryGetValue(BitConverter.ToUInt64(obj, 0), out string? className) || !TryParseEffect(old.Address, obj, className!, out var current)) { valid = false; break; }
                        refreshed.Add(current);
                    }
                    catch { valid = false; break; }
                }
                if (valid) { _cachedEffects = refreshed; return refreshed; }
            }
            var scanned = FindPageEffects(handle, moduleBase, vtableRvas);
            _cachedPid = pid;
            _cachedModuleBase = moduleBase.ToInt64();
            _cachedEffects = scanned;
            return scanned;
        }
    }

    static bool TryParseEffect(IntPtr address, byte[] obj, string className, out EffectObject effect)
    {
        effect = default;
        if (obj[0x120] > 1 || obj[0x121] > 1 || obj[0x122] > 1 || obj[0x123] > 1) return false;
        float brightness = BitConverter.ToSingle(obj, BrightnessOffset);
        int temperature = BitConverter.ToInt32(obj, 0x128);
        int tint = BitConverter.ToInt32(obj, 0x12C);
        int fps = BitConverter.ToInt32(obj, 0xF8);
        if (!float.IsFinite(brightness) || brightness is < 0 or > 100 || fps is < 1 or > 240 || temperature is < -100 or > 100 || tint is < -100 or > 100) return false;
        effect = new EffectObject(address, obj[EffectEnabledOffset] != 0, brightness, className);
        return true;
    }
    static List<EffectObject> FindPageEffects(IntPtr handle, IntPtr moduleBase, Dictionary<int, string> effectVtableRvas)
    {
        ulong pageVtable = unchecked((ulong)(moduleBase.ToInt64() + EffectPageVtableRva));
        var effectVtables = effectVtableRvas.ToDictionary(kv => unchecked((ulong)(moduleBase.ToInt64() + kv.Key)), kv => kv.Value);
        var found = new List<EffectObject>();
        long address = 0;
        int mbiSize = Marshal.SizeOf<MEMORY_BASIC_INFORMATION>();
        while (address < 0x00007FFF_FFFF0000)
        {
            if (VirtualQueryEx(handle, new IntPtr(address), out var mbi, (IntPtr)mbiSize) == IntPtr.Zero) break;
            long size = mbi.RegionSize.ToInt64();
            if (size <= 0) break;
            bool readable = mbi.State == MemCommit && (mbi.Protect & (PageGuard | PageNoAccess)) == 0;
            if (readable && size <= 256L * 1024 * 1024)
            {
                const int chunkSize = 1024 * 1024;
                for (long offset = 0; offset < size; offset += chunkSize)
                {
                    int count = (int)Math.Min(chunkSize, size - offset);
                    byte[] data = new byte[count];
                    if (!ReadProcessMemory(handle, mbi.BaseAddress + (int)offset, data, count, out var read) || read.ToInt64() < 0x40) continue;
                    for (int i = 0; i <= read.ToInt64() - 0x40; i += 8)
                    {
                        if (BitConverter.ToUInt64(data, i) != pageVtable) continue;
                        long effectPointer = BitConverter.ToInt64(data, i + EffectPointerOffset);
                        if (effectPointer < 0x10000) continue;
                        try
                        {
                            byte[] effectData = ReadExact(handle, new IntPtr(effectPointer), 0x130);
                            if (!effectVtables.TryGetValue(BitConverter.ToUInt64(effectData, 0), out string? className)) continue;
                            if (TryParseEffect(new IntPtr(effectPointer), effectData, className!, out var effect)) found.Add(effect);
                        }
                        catch { }
                    }
                }
            }
            address = mbi.BaseAddress.ToInt64() + size;
        }
        return found.DistinctBy(e => e.Address).ToList();
    }
    static List<EffectObject> FindEffects(IntPtr handle, IntPtr moduleBase, Dictionary<int, string> vtableRvas)
    {
        var vtables = vtableRvas.ToDictionary(kv => unchecked((ulong)(moduleBase.ToInt64() + kv.Key)), kv => kv.Value);
        var found = new List<EffectObject>();
        long address = 0;
        int mbiSize = Marshal.SizeOf<MEMORY_BASIC_INFORMATION>();
        while (address < 0x00007FFF_FFFF0000)
        {
            if (VirtualQueryEx(handle, new IntPtr(address), out var mbi, (IntPtr)mbiSize) == IntPtr.Zero) break;
            long size = mbi.RegionSize.ToInt64();
            if (size <= 0) break;
            bool readable = mbi.State == MemCommit && (mbi.Protect & (PageGuard | PageNoAccess)) == 0;
            if (readable && size <= 256L * 1024 * 1024)
                ScanRegion(handle, mbi.BaseAddress, size, vtables, found);
            address = mbi.BaseAddress.ToInt64() + size;
        }
        return found.DistinctBy(e => e.Address).ToList();
    }

    static void ScanRegion(IntPtr handle, IntPtr region, long length, Dictionary<ulong, string> vtables, List<EffectObject> found)
    {
        const int chunkSize = 1024 * 1024;
        for (long offset = 0; offset < length; offset += chunkSize)
        {
            int count = (int)Math.Min(chunkSize, length - offset);
            byte[] data = new byte[count];
            if (!ReadProcessMemory(handle, region + (int)offset, data, count, out var read) || read.ToInt64() < 8) continue;
            int actual = (int)read.ToInt64();
            for (int i = 0; i <= actual - 8; i += 8)
            {
                ulong vtable = BitConverter.ToUInt64(data, i); if (!vtables.TryGetValue(vtable, out string? className)) continue;
                IntPtr candidate = region + checked((int)(offset + i));
                byte[] obj;
                try { obj = ReadExact(handle, candidate, 0x130); } catch { continue; }
                if (TryParseEffect(candidate, obj, className!, out var effect)) found.Add(effect);
            }
        }
    }

    static int FindUnique(byte[] data, byte[] pattern)
    {
        int found = -1;
        for (int i = 0; i <= data.Length - pattern.Length; i++) if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern))
        { if (found >= 0) throw new InvalidDataException("Effects 설정 시그니처가 중복됩니다."); found = i; }
        if (found < 0) throw new InvalidDataException("Effects 설정 시그니처를 찾지 못했습니다.");
        return found;
    }

    static DateTime SafeStartTime(Process p) { try { return p.StartTime; } catch { return DateTime.MaxValue; } }
    static byte[] ReadExact(IntPtr h, IntPtr a, int n) { byte[] b = new byte[n]; if (!ReadProcessMemory(h,a,b,n,out var r) || r.ToInt64()!=n) throw new Win32Exception(Marshal.GetLastWin32Error()); return b; }
    static void WriteExact(IntPtr h, IntPtr a, byte[] b) { if (!WriteProcessMemory(h,a,b,b.Length,out var n) || n.ToInt64()!=b.Length) throw new Win32Exception(Marshal.GetLastWin32Error()); }

    sealed class PeImage
    {
        readonly byte[] d; public ulong ImageBase { get; } public int ImageSize { get; } public List<Section> Sections { get; }=[];
        public PeImage(byte[] data) { d=data; int pe=I32(0x3C); int count=U16(pe+6); int opt=U16(pe+20); ImageBase=U64(pe+48); ImageSize=I32(pe+80); int table=pe+24+opt; for(int i=0;i<count;i++){int h=table+i*40;Sections.Add(new(I32(h+12),I32(h+16),I32(h+20)));} }
        int Offset(int rva){foreach(var s in Sections)if(rva>=s.VirtualAddress&&rva<s.VirtualAddress+s.RawSize)return s.RawOffset+rva-s.VirtualAddress;throw new InvalidDataException();}
        public int FileOffsetToRva(int o){foreach(var s in Sections)if(o>=s.RawOffset&&o<s.RawOffset+s.RawSize)return s.VirtualAddress+o-s.RawOffset;throw new InvalidDataException();}
        public int U32(int rva)=>I32(Offset(rva)); public string TypeName(int td){int o=Offset(td)+16;int e=Array.IndexOf(d,(byte)0,o);return Encoding.ASCII.GetString(d,o,e-o);}
        int I32(int o)=>BitConverter.ToInt32(d,o); int U16(int o)=>BitConverter.ToUInt16(d,o); ulong U64(int o)=>BitConverter.ToUInt64(d,o);
    }
    readonly record struct Section(int VirtualAddress,int RawSize,int RawOffset);
    readonly record struct PluginLayout(Dictionary<int,string> Vtables,int GlobalBrightnessRva);
    readonly record struct EffectObject(IntPtr Address,bool Enabled,float Brightness,string ClassName);

    [StructLayout(LayoutKind.Sequential)] struct MEMORY_BASIC_INFORMATION { public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public ushort PartitionId; public IntPtr RegionSize; public uint State, Protect, Type; }
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenProcess(uint a,bool i,int p);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool ReadProcessMemory(IntPtr h,IntPtr a,byte[] b,int n,out IntPtr r);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool WriteProcessMemory(IntPtr h,IntPtr a,byte[] b,int n,out IntPtr w);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr VirtualQueryEx(IntPtr h,IntPtr a,out MEMORY_BASIC_INFORMATION m,IntPtr n);
}

internal readonly record struct EffectsState(int ProcessId, int Brightness, int ActiveEffects, string EffectClasses, string PluginVersion);




