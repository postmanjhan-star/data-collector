using System.Runtime.InteropServices;
using System.Text;
using System.IO.Ports;
using Microsoft.Win32;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed record LocalScanner(string Kind, string Endpoint, string Label);
internal static class LocalScannerDiscovery
{
    // These are product identities, never a substitute for matching the full
    // device path. A receiver or virtual keyboard is not a dedicated scanner.
    internal static bool IsBarcodeScanner(string path) =>
        path.StartsWith(@"\\?\HID#VID_27DD&PID_0104#", StringComparison.OrdinalIgnoreCase);

    public static List<LocalScanner> Enumerate()
    {
        var devices = RawKeyboardWindow.ListKeyboards().Select(path => new LocalScanner("hid",path,Friendly(path))).ToList();
        devices.AddRange(SerialPort.GetPortNames().OrderBy(x=>x).Select(p=>new LocalScanner("serial",p,"COM 裝置（需收碼驗證）")));
        return devices;
    }
    static string Friendly(string path)
    {
        if (IsBarcodeScanner(path)) return "2D BarCode Scanner（條碼掃描器）· VID_27DD&PID_0104";
        if (path.StartsWith(@"\\?\HID#VID_046D&PID_C548&", StringComparison.OrdinalIgnoreCase))
            return "Logitech USB 接收器 · VID_046D&PID_C548";
        try
        {
            var segments = path.Split('#');
            if (segments.Length >= 3)
            {
                var first = segments[0].Replace(@"\\?\","");
                using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{first}\{segments[1]}\{segments[2]}");
                string? name = key?.GetValue("FriendlyName") as string ?? key?.GetValue("DeviceDesc") as string;
                if (!string.IsNullOrWhiteSpace(name)) return name.Split(';').Last() + " · " + segments[1];
                return "HID 鍵盤介面 · " + segments[1];
            }
        }
        catch { }
        return "HID 鍵盤介面（需收碼驗證）";
    }
}
internal sealed class RawKeyboardWindow : NativeWindow, IDisposable
{
    const uint RIM_TYPEKEYBOARD = 1, RID_INPUT = 0x10000003, RIDI_DEVICENAME = 0x20000007;
    const int WM_INPUT = 0x00FF, WM_INPUT_DEVICE_CHANGE = 0x00FE;
    [StructLayout(LayoutKind.Sequential)] struct DeviceList { public IntPtr Handle; public uint Type; }
    [StructLayout(LayoutKind.Sequential)] struct Registration { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential)] struct Header { public uint Type, Size; public IntPtr Device, WParam; }
    [StructLayout(LayoutKind.Sequential)] struct Keyboard { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, Extra; }
    [DllImport("user32.dll", SetLastError=true)] static extern uint GetRawInputDeviceList([Out] DeviceList[]? list, ref uint count, uint size);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern uint GetRawInputDeviceInfo(IntPtr device,uint command, StringBuilder? data, ref uint size);
    [DllImport("user32.dll", SetLastError=true)] static extern bool RegisterRawInputDevices(Registration[] devices,uint count,uint size);
    [DllImport("user32.dll", SetLastError=true)] static extern uint GetRawInputData(IntPtr handle,uint command,IntPtr data,ref uint size,uint headerSize);
    static string? Name(IntPtr handle)
    {
        uint size=0;
        if (GetRawInputDeviceInfo(handle,RIDI_DEVICENAME,null,ref size)==uint.MaxValue || size==0) return null;
        var sb=new StringBuilder((int)size+1);
        return GetRawInputDeviceInfo(handle,RIDI_DEVICENAME,sb,ref size)==uint.MaxValue ? null : sb.ToString();
    }
    public static IReadOnlyList<string> ListKeyboards()
    {
        uint count=0, size=(uint)Marshal.SizeOf<DeviceList>();
        for(int attempt=0;attempt<3;attempt++)
        {
            if(GetRawInputDeviceList(null,ref count,size)==uint.MaxValue) throw new System.ComponentModel.Win32Exception();
            if(count==0)return Array.Empty<string>();
            var entries=new DeviceList[count];
            uint actual=GetRawInputDeviceList(entries,ref count,size);
            if(actual==uint.MaxValue)continue;
            return entries.Take((int)actual).Where(x=>x.Type==RIM_TYPEKEYBOARD).Select(x=>Name(x.Handle))
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x).ToArray();
        }
        throw new System.ComponentModel.Win32Exception();
    }
    sealed class Buffer { public StringBuilder Text = new(); public bool Shift, Invalid; public long Last; }
    readonly Dictionary<string,EdgeScannerProfile> _allowed;
    readonly Dictionary<IntPtr,(EdgeScannerProfile Profile,Buffer Buffer)> _buffers = new();
    readonly Action<EdgeScannerProfile,string> _scan;
    readonly bool _pairing;
    public RawKeyboardWindow(IEnumerable<EdgeScannerProfile> profiles,Action<EdgeScannerProfile,string> scan, bool pairing=false)
    {
        _allowed=profiles.Where(d=>d.Kind=="hid").ToDictionary(d=>d.Endpoint,StringComparer.OrdinalIgnoreCase);
        _scan=scan; _pairing=pairing;
        CreateHandle(new CreateParams { Caption="Collector Raw Input", Parent=new IntPtr(-3) });
        if(!RegisterRawInputDevices(new[]{new Registration{Page=1,Usage=6,Flags=0x100|0x2000,Target=Handle}},1,(uint)Marshal.SizeOf<Registration>()))
        { DestroyHandle(); throw new System.ComponentModel.Win32Exception(); }
    }
    protected override void WndProc(ref Message m)
    {
        try
        {
            if(m.Msg==WM_INPUT_DEVICE_CHANGE) _buffers.Remove(m.LParam);
            if(m.Msg==WM_INPUT) Read(m.LParam);
        }
        catch(Exception ex) { AppLog.WriteLine($"[HID] {ex.GetType().Name}: {ex.Message}"); }
        finally { base.WndProc(ref m); }
    }
    void Read(IntPtr input)
    {
        uint size=0, hs=(uint)Marshal.SizeOf<Header>();
        if(GetRawInputData(input,RID_INPUT,IntPtr.Zero,ref size,hs)==uint.MaxValue || size<hs+(uint)Marshal.SizeOf<Keyboard>())return;
        IntPtr ptr=Marshal.AllocHGlobal((int)size);
        try
        {
            if(GetRawInputData(input,RID_INPUT,ptr,ref size,hs)!=size)return;
            var header=Marshal.PtrToStructure<Header>(ptr);
            if(header.Type!=RIM_TYPEKEYBOARD || header.Device==IntPtr.Zero)return;
            if(!_buffers.TryGetValue(header.Device,out var pair))
            {
                string? path=Name(header.Device);
                if(path is null || !_allowed.TryGetValue(path,out var profile))return; // never store unselected keyboard input
                pair=(profile,new Buffer());_buffers[header.Device]=pair;
            }
            var k=Marshal.PtrToStructure<Keyboard>(IntPtr.Add(ptr,(int)hs));
            var b=pair.Buffer;
            bool release=(k.Flags&1)!=0;
            if(k.VKey is 16 or 160 or 161){b.Shift=!release;return;}
            if(release)return;
            long now=Environment.TickCount64;
            if(now-b.Last>2000){b.Text.Clear();b.Invalid=false;}
            b.Last=now;
            if((_pairing && k.VKey is 9 or 13) || k.VKey==(pair.Profile.Framing=="tab" ? 9 : 13))
            {
                if(!b.Invalid && b.Text.Length>0)
                {
                    if(_pairing) pair.Profile.Framing=k.VKey==9?"tab":"enter";
                    _scan(pair.Profile,b.Text.ToString());
                }
                b.Text.Clear();b.Invalid=false;return;
            }
            char? ch=TranslateUs(k.VKey,b.Shift);
            if(ch is null || b.Text.Length>=4096){b.Invalid=true;return;}
            if(!b.Invalid)b.Text.Append(ch.Value);
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }
    internal static char? TranslateUs(int key,bool shift)
    {
        if(key>=65 && key<=90)return (char)(shift?key:key+32);
        if(key>=48 && key<=57)return shift?")!@#$%^&*("[key-48]:(char)key;
        if(key>=96 && key<=105)return (char)('0'+key-96);
        return key switch {32=>' ',186=>shift?':':';',187=>shift?'+':'=',188=>shift?'<':',',
            189=>shift?'_':'-',190=>shift?'>':'.',191=>shift?'?':'/',192=>shift?'~':'`',
            219=>shift?'{':'[',220=>shift?'|':'\\',221=>shift?'}':']',222=>shift?'"':'\'',
            106=>'*',107=>'+',109=>'-',110=>'.',111=>'/',_=>null};
    }
    public void Dispose()
    {
        RegisterRawInputDevices(new[]{new Registration{Page=1,Usage=6,Flags=1,Target=IntPtr.Zero}},1,(uint)Marshal.SizeOf<Registration>());
        _buffers.Clear();
        if(Handle!=IntPtr.Zero)DestroyHandle();
    }
}
