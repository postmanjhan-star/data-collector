using System.IO.Ports;
using System.Text.RegularExpressions;

namespace HF811Collector;

public sealed class ScannerSource
{
    public string Mode { get; set; } = "serial";
    public string DeviceId { get; set; } = "";
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 55256;
    public string Framing { get; set; } = "lf";
    public int IdleGapMs { get; set; } = 100;
    public string HidPath { get; set; } = "";
    public string HidSuffix { get; set; } = "Enter";
    public string ComPort { get; set; } = "";
    public int BaudRate { get; set; } = 9600;
    public int DataBits { get; set; } = 8;
    public string Parity { get; set; } = "None";
    public string StopBits { get; set; } = "One";

    public void Apply(Settings c)
    {
        c.Mode = Mode; c.DeviceId = DeviceId; c.Host = Host; c.Port = Port;
        c.Framing = Framing; c.IdleGapMs = IdleGapMs; c.HidPath = HidPath;
        c.HidSuffix = HidSuffix; c.ComPort = ComPort; c.BaudRate = BaudRate;
        c.DataBits = DataBits; c.Parity = Parity; c.StopBits = StopBits;
    }

    public static void ValidateAll(IReadOnlyList<Settings> sources)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var endpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in sources)
        {
            if (string.IsNullOrWhiteSpace(c.DeviceId) || !ids.Add(c.DeviceId.Trim()))
                throw new ArgumentException("Each scanner requires a unique DeviceId.");
            if (c.IdleGapMs <= 0 || c.Framing is not ("lf" or "cr" or "crlf" or "idle"))
                throw new ArgumentException("Invalid framing or idle gap.");
            string endpoint;
            switch (c.Mode)
            {
                case "connect":
                case "listen":
                    if (string.IsNullOrWhiteSpace(c.Host) || c.Port is < 1 or > 65535)
                        throw new ArgumentException("Invalid TCP endpoint.");
                    if (c.Mode == "listen" && !System.Net.IPAddress.TryParse(c.Host, out _))
                        throw new ArgumentException("Listen requires a local IP.");
                    if (c.Mode == "listen" && c.Port == c.ApiPort)
                        throw new ArgumentException("Listen port conflicts with local API.");
                    endpoint = $"{c.Mode}:{c.Host}:{c.Port}";
                    break;
                case "serial":
                    if (!Regex.IsMatch(c.ComPort ?? "", @"^COM[1-9][0-9]*$", RegexOptions.IgnoreCase)
                        || c.BaudRate <= 0 || c.BaudRate > 4000000 || c.DataBits is < 5 or > 8
                        || c.Parity is not ("None" or "Odd" or "Even" or "Mark" or "Space")
                        || c.StopBits is not ("One" or "Two" or "OnePointFive"))
                        throw new ArgumentException("Invalid serial settings.");
                    endpoint = "serial:" + c.ComPort;
                    break;
                case "hid":
                    if (string.IsNullOrWhiteSpace(c.HidPath) || c.HidSuffix is not ("Enter" or "Tab" or "Idle"))
                        throw new ArgumentException("Bind an exact HID device path and suffix.");
                    endpoint = "hid:" + c.HidPath;
                    break;
                default: throw new ArgumentException("Unsupported scanner mode.");
            }
            if (!endpoints.Add(endpoint)) throw new ArgumentException("Duplicate scanner endpoint.");
        }
    }

    public static void SelfTest()
    {
        var cfg = new Settings { Mode = "serial", ComPort = "COM3", DeviceId = "serial" };
        cfg.AdditionalSources.Add(new ScannerSource { Mode = "hid", DeviceId = "usb", HidPath = "test-path" });
        cfg.ValidateSources();
        if (cfg.Sources().Count != 2 || cfg.Sources()[1].HidPath != "test-path")
            throw new Exception("Source expansion failed");
        var folder = Path.Combine(Path.GetTempPath(), "collector-device-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using var store = new ScanStore(Path.Combine(folder, "test.sqlite3"), 2000, "NOREAD");
            var bytes = System.Text.Encoding.UTF8.GetBytes("SAME");
            store.Save(bytes, "one", "serial:COM3");
            store.Save(bytes, "two", "hid:test");
            store.Save(bytes, "one", "serial:COM3");
            var stats = store.StatsByDevice();
            if (stats.Count != 2 || stats[0].Duplicates != 1 || stats[1].Duplicates != 0)
                throw new Exception("Per-device dedup/statistics failed");
        }
        finally { Directory.Delete(folder, recursive: true); }
        cfg.AdditionalSources.Add(new ScannerSource { Mode = "serial", ComPort = "COM3", DeviceId = "duplicate" });
        try { cfg.ValidateSources(); }
        catch (ArgumentException) { return; }
        throw new Exception("Duplicate endpoint accepted");
    }
}

public static class ScannerRuntime
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> States =
        new(StringComparer.OrdinalIgnoreCase);
    public static void Set(string deviceId, string status) => States[deviceId] = status;
    public static string Get(string deviceId) => States.TryGetValue(deviceId, out var value) ? value : "Waiting";
    public static void Clear() => States.Clear();
}

public static class ScannerWorkers
{
    public static async Task RunAsync(IEnumerable<Func<CancellationToken, Task>> workers, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var tasks = new List<Task>();
        try
        {
            foreach (var worker in workers) tasks.Add(worker(stop.Token));
            if (tasks.Count == 0) throw new InvalidOperationException("No scanner sources");
            var done = await Task.WhenAny(tasks);
            await done;
            if (!token.IsCancellationRequested) throw new InvalidOperationException("Scanner worker exited unexpectedly.");
        }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(tasks); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}

public static class SerialScanner
{
    public static Task RunAsync(Settings cfg, ScanStore store, CancellationToken token) =>
        Task.Run(() => Run(cfg, store, token), token);

    private static void Run(Settings cfg, ScanStore store, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var port = new SerialPort(cfg.ComPort, cfg.BaudRate, Enum.Parse<Parity>(cfg.Parity),
                    cfg.DataBits, Enum.Parse<StopBits>(cfg.StopBits))
                { ReadTimeout = Math.Min(100, cfg.IdleGapMs), Handshake = Handshake.None };
                ScannerRuntime.Set(cfg.DeviceId, "Connecting");
                AppLog.WriteLine($"[Collector] Connecting to {cfg.DeviceId} / {cfg.ComPort}");
                port.Open();
                ScannerRuntime.Set(cfg.DeviceId, "Connected");
                AppLog.WriteLine($"[Collector] Scanner connected: {cfg.DeviceId} / {cfg.ComPort}");
                var bytes = new byte[2048];
                var framer = cfg.Framing == "idle" ? null : new BarcodeFramer(cfg.Framing);
                using var pending = new MemoryStream();
                long last = 0;
                while (!token.IsCancellationRequested)
                {
                    int n;
                    try { n = port.Read(bytes, 0, bytes.Length); }
                    catch (TimeoutException)
                    {
                        if (framer == null && pending.Length > 0 && Environment.TickCount64 - last >= cfg.IdleGapMs)
                        {
                            store.Save(pending.ToArray(), cfg.DeviceId, "serial:" + cfg.ComPort);
                            pending.SetLength(0);
                        }
                        continue;
                    }
                    if (n <= 0) continue;
                    if (framer != null)
                    {
                        foreach (var frame in framer.Feed(bytes.AsSpan(0, n)))
                            store.Save(frame, cfg.DeviceId, "serial:" + cfg.ComPort);
                    }
                    else
                    {
                        pending.Write(bytes, 0, n);
                        last = Environment.TickCount64;
                        if (pending.Length > 4096) throw new InvalidDataException("Serial frame exceeds 4096 bytes");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { AppLog.WriteLine($"[Collector] Connection error: {cfg.DeviceId} / {cfg.ComPort}: {ex.Message}"); }
            ScannerRuntime.Set(cfg.DeviceId, "Waiting");
            if (token.WaitHandle.WaitOne(cfg.ReconnectMs)) break;
        }
    }
}
