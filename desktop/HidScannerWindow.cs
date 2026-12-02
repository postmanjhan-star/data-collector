using System.Runtime.InteropServices;
using System.Text;
using HF811Collector;

namespace HF811Collector.Desktop;

internal static class RawKeyboard
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct DeviceList { public IntPtr Handle; public uint Type; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Registration { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Header { public uint Type, Size; public IntPtr Device, WParam; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Key { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, Extra; }
    [DllImport("user32.dll", SetLastError = true)] internal static extern uint GetRawInputDeviceList(
        [Out] DeviceList[]? list, ref uint count, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, StringBuilder? data, ref uint size);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] internal static extern uint GetRawInputData(
        IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);

    internal static string? Path(IntPtr handle)
    {
        uint count = 0;
        if (GetRawInputDeviceInfo(handle, 0x20000007, null, ref count) == uint.MaxValue || count == 0 || count > 32768) return null;
        var b = new StringBuilder((int)count + 1);
        return GetRawInputDeviceInfo(handle, 0x20000007, b, ref count) == uint.MaxValue ? null : b.ToString();
    }

    internal static IReadOnlyDictionary<IntPtr, string> Devices()
    {
        uint count = 0, size = (uint)Marshal.SizeOf<DeviceList>();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetRawInputDeviceList(null, ref count, size) == uint.MaxValue)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            if (count == 0) return new Dictionary<IntPtr, string>();
            var list = new DeviceList[count];
            var n = GetRawInputDeviceList(list, ref count, size);
            if (n == uint.MaxValue) continue;
            var result = new Dictionary<IntPtr, string>();
            foreach (var item in list.Take((int)n))
                if (item.Type == 1 && Path(item.Handle) is string path)
                    result[item.Handle] = path;
            return result;
        }
        throw new InvalidOperationException("USB device list changed during enumeration.");
    }
}

internal sealed class HidFrame
{
    private readonly StringBuilder _pending = new();
    private bool _leftShift, _rightShift, _invalid, _capsLock;
    private long _last;
    internal string? Feed(RawKeyboard.Key key, string suffix, int gap, long now)
    {
        bool up = (key.Flags & 1) != 0;
        if (key.VKey is 0x10 or 0xA0 or 0xA1)
        {
            if (key.VKey == 0xA1 || key.MakeCode == 0x36) _rightShift = !up;
            else _leftShift = !up;
            return null;
        }
        if (up || key.VKey == 255) return null;
        if (key.VKey == 0x14) { _capsLock = !_capsLock; return null; }
        if (key.VKey == 13 || key.VKey == 9)
            return (key.VKey == 13 && suffix == "Enter") || (key.VKey == 9 && suffix == "Tab")
                ? Finish() : ResetInvalid();
        if (suffix != "Idle" && _pending.Length > 0 && now - _last > Math.Max(1000, gap))
        { _pending.Clear(); _invalid = false; }
        _last = now;
        char? c = Decode(key.VKey, _leftShift || _rightShift, _capsLock);
        if (c is null || _pending.Length >= 4096) { _invalid = true; return null; }
        if (!_invalid) _pending.Append(c.Value);
        return null;
    }
    private string? ResetInvalid() { _pending.Clear(); _invalid = false; return null; }
    internal string? Idle(string suffix, int gap, long now) =>
        suffix == "Idle" && now - _last >= gap && (_pending.Length > 0 || _invalid) ? Finish() : null;
    private string? Finish()
    {
        var result = !_invalid && _pending.Length > 0 ? _pending.ToString() : null;
        _pending.Clear(); _invalid = false;
        return result;
    }
    // Explicit US keyboard mapping: configure scanner keyboard country as US.
    internal static char? Decode(int vk, bool shift, bool caps = false)
    {
        if (vk >= 65 && vk <= 90) return (char)((shift ^ caps) ? vk : vk + 32);
        if (vk >= 48 && vk <= 57) return shift ? ")!@#$%^&*("[vk - 48] : (char)vk;
        if (vk >= 96 && vk <= 105) return (char)('0' + vk - 96);
        return vk switch
        {
            32 => ' ', 0xBA => shift ? ':' : ';', 0xBB => shift ? '+' : '=',
            0xBC => shift ? '<' : ',', 0xBD => shift ? '_' : '-', 0xBE => shift ? '>' : '.',
            0xBF => shift ? '?' : '/', 0xC0 => shift ? '~' : '\x60',
            0xDB => shift ? '{' : '[', 0xDC => shift ? '|' : '\\', 0xDD => shift ? '}' : ']',
            0xDE => shift ? '"' : '\'', 0x6A => '*', 0x6B => '+', 0x6D => '-', 0x6E => '.', 0x6F => '/',
            _ => null
        };
    }
}

internal sealed class HidScannerWindow : NativeWindow, IDisposable
{
    private readonly Settings[] _sources;
    private readonly ScanStore _store;
    private readonly Dictionary<IntPtr, (Settings Config, HidFrame Frame)> _bound = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 25 };
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationToken _token;
    private long _lastDiscovery;
    private bool _registered, _disposed;

    private HidScannerWindow(Settings[] sources, ScanStore store, CancellationToken token)
    { _sources = sources; _store = store; _token = token; }

    internal static async Task RunAsync(Settings[] sources, ScanStore store, CancellationToken token)
    {
        // Called on the WinForms UI thread; the hidden window has its own message sink.
        using var window = new HidScannerWindow(sources, store, token);
        window.Start();
        await window._done.Task;
    }

    private void Start()
    {
        CreateHandle(new CreateParams { Caption = "Collector USB scanner sink", Parent = new IntPtr(-3) });
        var registration = new RawKeyboard.Registration { Page = 1, Usage = 6, Flags = 0x100 | 0x2000, Target = Handle };
        if (!RawKeyboard.RegisterRawInputDevices(new[] { registration }, 1, (uint)Marshal.SizeOf<RawKeyboard.Registration>()))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        _registered = true;
        foreach (var cfg in _sources) ScannerRuntime.Set(cfg.DeviceId, "Waiting");
        RefreshDevices();
        _timer.Tick += (_, _) =>
        {
            try
            {
                if (_token.IsCancellationRequested) { _done.TrySetCanceled(_token); return; }
                long now = Environment.TickCount64;
                if (now - _lastDiscovery >= 1000) RefreshDevices();
                foreach (var (cfg, frame) in _bound.Values)
                    Save(cfg, frame.Idle(cfg.HidSuffix, cfg.IdleGapMs, now));
            }
            catch (Exception ex) { _done.TrySetException(ex); }
        };
        _timer.Start();
    }

    private void RefreshDevices()
    {
        _lastDiscovery = Environment.TickCount64;
        var devices = RawKeyboard.Devices();
        foreach (var old in _bound.Keys.ToArray())
            if (!devices.TryGetValue(old, out var path) || !string.Equals(path, _bound[old].Config.HidPath, StringComparison.OrdinalIgnoreCase))
            {
                AppLog.WriteLine($"[Collector] Scanner disconnected: {_bound[old].Config.DeviceId}");
                ScannerRuntime.Set(_bound[old].Config.DeviceId, "Waiting");
                _bound.Remove(old);
            }
        foreach (var (handle, path) in devices)
        {
            if (_bound.ContainsKey(handle)) continue;
            var cfg = _sources.FirstOrDefault(s => string.Equals(s.HidPath, path, StringComparison.OrdinalIgnoreCase));
            if (cfg == null) continue;
            _bound.Add(handle, (cfg, new HidFrame()));
            ScannerRuntime.Set(cfg.DeviceId, "Connected");
            AppLog.WriteLine($"[Collector] Scanner connected: {cfg.DeviceId} / USB HID");
        }
    }
    protected override void WndProc(ref Message m)
    {
        try
        {
            if (m.Msg == 0x00FE) RefreshDevices();
            if (m.Msg == 0x00FF && !_token.IsCancellationRequested && !_done.Task.IsCompleted)
            {
                uint size = 0, header = (uint)Marshal.SizeOf<RawKeyboard.Header>();
                if (RawKeyboard.GetRawInputData(m.LParam, 0x10000003, IntPtr.Zero, ref size, header) != uint.MaxValue
                    && size >= header + Marshal.SizeOf<RawKeyboard.Key>() && size <= 4096)
                {
                    IntPtr data = Marshal.AllocHGlobal((int)size);
                    try
                    {
                        if (RawKeyboard.GetRawInputData(m.LParam, 0x10000003, data, ref size, header) == size)
                        {
                            var h = Marshal.PtrToStructure<RawKeyboard.Header>(data);
                            if (h.Type == 1 && _bound.TryGetValue(h.Device, out var bound))
                            {
                                // Revalidate path to avoid stale/reused handles after hot unplug.
                                if (string.Equals(RawKeyboard.Path(h.Device), bound.Config.HidPath, StringComparison.OrdinalIgnoreCase))
                                {
                                    var k = Marshal.PtrToStructure<RawKeyboard.Key>(IntPtr.Add(data, (int)header));
                                    Save(bound.Config, bound.Frame.Feed(k, bound.Config.HidSuffix, bound.Config.IdleGapMs, Environment.TickCount64));
                                }
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(data); }
                }
            }
        }
        catch (Exception ex) { _done.TrySetException(ex); }
        base.WndProc(ref m);
    }

    private void Save(Settings cfg, string? barcode)
    {
        if (barcode != null && !_token.IsCancellationRequested)
            _store.Save(Encoding.UTF8.GetBytes(barcode), cfg.DeviceId, "hid:" + cfg.HidPath);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop(); _timer.Dispose();
        if (_registered)
            RawKeyboard.RegisterRawInputDevices(new[] { new RawKeyboard.Registration { Page = 1, Usage = 6, Flags = 1 } }, 1,
                (uint)Marshal.SizeOf<RawKeyboard.Registration>());
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
    internal static void SelfTest()
    {
        var frame = new HidFrame();
        frame.Feed(new RawKeyboard.Key { VKey = 0x10, MakeCode = 0x2A }, "Enter", 100, 0);
        frame.Feed(new RawKeyboard.Key { VKey = 65 }, "Enter", 100, 1);
        frame.Feed(new RawKeyboard.Key { VKey = 0x10, MakeCode = 0x2A, Flags = 1 }, "Enter", 100, 2);
        frame.Feed(new RawKeyboard.Key { VKey = 49 }, "Enter", 100, 3);
        if (frame.Feed(new RawKeyboard.Key { VKey = 13 }, "Enter", 100, 4) != "A1")
            throw new Exception("HID framing failed");
        frame.Feed(new RawKeyboard.Key { VKey = 0x70 }, "Enter", 100, 5);
        frame.Feed(new RawKeyboard.Key { VKey = 66 }, "Enter", 100, 6);
        if (frame.Feed(new RawKeyboard.Key { VKey = 13 }, "Enter", 100, 7) != null)
            throw new Exception("Invalid HID input accepted");
    }
}
