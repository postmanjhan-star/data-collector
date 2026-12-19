using System.IO.Ports;
using System.Net;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;

namespace HF811Collector;

public sealed class EdgeScannerProfile
{
    public string Kind { get; set; } = "hid";
    public string Endpoint { get; set; } = "";
    public int Port { get; set; } = 9600; // serial baud or TCP port; unused for HID
    public string DeviceId { get; set; } = "";
    public string Role { get; set; } = "manual";
    public string Framing { get; set; } = "lf";
}
public sealed class EdgeOptions
{
    // SODA v3 MAX_DEVICES_PER_COLLECTOR applies to the entire inventory.
    private const int ManagedDeviceLimit = 33;

    // Old configs intentionally start in safe test mode; v1 database is not replayed.
    public bool TestMode { get; set; } = true;
    public bool PrimaryTcpEnabled { get; set; } = true;
    public string PrimaryRole { get; set; } = "manual";
    public List<EdgeScannerProfile> Devices { get; set; } = new();
    public bool MqttEnabled { get; set; }
    public bool ManagedMqtt { get; set; } // explicit opt-in; legacy profiles remain unchanged
    // An independent durable raw-ingest receipt. This never means MES pass approval.
    public bool RequireNasReceipt { get; set; } = false;
    public bool IsManaged => MqttEnabled && ManagedMqtt;
    public string MqttHost { get; set; } = "";
    public int MqttPort { get; set; } = 8883;
    public bool MqttTls { get; set; } = true;
    public string MqttUsername { get; set; } = "";
    // Null preserves the matching legacy scoped store; empty records an explicit clear.
    public string? MqttTestPasswordDpapi { get; set; }
    public string? MqttProductionPasswordDpapi { get; set; }
    public string MqttPrefix { get; set; } = "factory/collector";
    public string SodaServerUrl { get; set; } = "";
    public string SodaHttpsCaFile { get; set; } = "";
    public string SodaHttpsRootSha256 { get; set; } = "";
    public string MqttCaFile { get; set; } = "";
    public string MqttTrustedRootSha256 { get; set; } = "";
    public string MqttCaSha256Fingerprint { get; set; } = "";

    public static bool IsLoopback(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));
    static bool ValidRole(string r) => r is "manual" or "top" or "bottom";
    public void Validate(Settings cfg)
    {
        if (RequireNasReceipt && !ManagedMqtt)
            throw new ArgumentException("NAS 收件確認僅支援 SODA 管理式 MQTT v3");
        if (Devices is null || Devices.Count > 32) throw new ArgumentException("最多 32 個額外設備");
        if (!ValidRole(PrimaryRole)) throw new ArgumentException("主 TCP 設備角色無效");
        ScannerProfile.ValidateAll(cfg.ScannerProfiles, cfg.ApiPort);
        bool hasProfiles = cfg.ScannerProfiles.Count > 0;
        if (hasProfiles && Devices.Any(d => d?.Kind != "hid"))
            throw new ArgumentException("使用進階掃描器清單時，Edge 額外設備僅允許 USB HID；TCP / COM 請在掃描器清單管理");
        if (!hasProfiles && !PrimaryTcpEnabled && Devices.Count == 0) throw new ArgumentException("至少啟用一個掃描設備");
        if (!TestMode && !hasProfiles && PrimaryTcpEnabled && IsLoopback(cfg.Host)) throw new ArgumentException("本機 TCP 模擬器只能使用測試模式");
        if (MqttEnabled && cfg.SyncEnabled && !TestMode) throw new ArgumentException("正式模式請擇一使用 HTTP 或 MQTT，避免重複過站");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var endpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var listenPorts = new HashSet<int> { cfg.ApiPort };
        foreach (var profile in cfg.ScannerProfiles)
        {
            if (!ids.Add(profile.DeviceId.Trim()))
                throw new ArgumentException("掃描器代號重複");
            if (!TestMode && profile.Transport.StartsWith("tcp-") && IsLoopback(profile.Host))
                throw new ArgumentException("本機 TCP 模擬器只能使用測試模式");
        }
        if (!hasProfiles && PrimaryTcpEnabled)
        {
            ids.Add(cfg.DeviceId);
            endpoints.Add($"tcp-{cfg.Mode}:{cfg.Host}:{cfg.Port}");
            if (cfg.Mode == "listen" && !listenPorts.Add(cfg.Port)) throw new ArgumentException("掃描器與本機 API 監聽 Port 衝突");
        }
        foreach (var d in Devices)
        {
            if (d is null || string.IsNullOrWhiteSpace(d.DeviceId) || d.DeviceId.Length > 96 || !ids.Add(d.DeviceId) ||
                string.IsNullOrWhiteSpace(d.Endpoint) || !ValidRole(d.Role))
                throw new ArgumentException("設備代號必須唯一，並指定有效端點與角色");
            if (d.Kind is not ("hid" or "serial" or "tcp-connect" or "tcp-listen")) throw new ArgumentException("未知設備類型");
            if (!endpoints.Add(d.Kind + ":" + d.Endpoint + (d.Kind.StartsWith("tcp-") ? ":" + d.Port : "")))
                throw new ArgumentException("同一設備端點不可重複設定");
            if (d.Kind == "hid")
            {
                if (d.Framing is not ("enter" or "tab")) throw new ArgumentException("HID 尾碼使用 enter 或 tab");
            }
            else if (d.Kind == "serial")
            {
                if (d.Port < 300 || d.Port > 921600 || d.Framing is not ("lf" or "cr" or "crlf"))
                    throw new ArgumentException("COM 設備需設定有效 baud rate 與 CR/LF 尾碼");
            }
            else
            {
                if (d.Port is < 1 or > 65535 || d.Framing is not ("lf" or "cr" or "crlf" or "idle"))
                    throw new ArgumentException("TCP 設備 Port 或分隔符無效");
                if (d.Kind == "tcp-listen" && (!IPAddress.TryParse(d.Endpoint, out _) || !listenPorts.Add(d.Port))) throw new ArgumentException("TCP listen 必須是本機 IP 且監聽 Port 不可衝突");
                if (!TestMode && IsLoopback(d.Endpoint)) throw new ArgumentException("本機 TCP 模擬器只能使用測試模式");
            }
        }
        // ids reflects the same precedence as ManagedProtocol.Inventory: profiles
        // replace the primary TCP device, then all extra devices are appended.
        if (IsManaged && ids.Count > ManagedDeviceLimit)
            throw new ArgumentException($"SODA 管理模式每台 Collector 最多 {ManagedDeviceLimit} 個設備，目前共 {ids.Count} 個。請減少設備或分配給另一台 Collector。");
        if (MqttEnabled)
        {
            if (ManagedMqtt && (!MqttTls || string.IsNullOrWhiteSpace(MqttUsername) || MqttPrefix != "factory/collector" || !ManagedProtocol.ValidId(cfg.CollectorId) || (!hasProfiles && PrimaryTcpEnabled && !ManagedProtocol.ValidId(cfg.DeviceId)) || cfg.ScannerProfiles.Any(p => !ManagedProtocol.ValidId(p.DeviceId.Trim())) || Devices.Any(d => !ManagedProtocol.ValidId(d.DeviceId))))
                throw new ArgumentException("SODA 管理模式需要 TLS、獨立帳號、factory/collector prefix 與有效的 Collector/設備代號 (A-Z, a-z, 0-9, _.-)");
            if (string.IsNullOrWhiteSpace(MqttHost) || MqttPort is < 1 or > 65535 ||
                string.IsNullOrWhiteSpace(MqttPrefix) || MqttPrefix.Split('/').Any(s => s.Length == 0 || s.Any(c => c is '+' or '#' or '\0' || char.IsWhiteSpace(c))))
                throw new ArgumentException("MQTT 主機、Port 或 Topic prefix 無效");
            if (MqttTls && !string.IsNullOrWhiteSpace(MqttCaFile) && !File.Exists(MqttCaFile))
                throw new ArgumentException("指定的內部 CA 憑證檔不存在");
        }
    }
    public string RoleOf(string deviceId, string primaryId) => deviceId == primaryId ? PrimaryRole :
        Devices.FirstOrDefault(d => d.DeviceId == deviceId)?.Role ?? "manual";
}
public static class EdgeRuntime
{
    public static string DatabaseFor(string legacyPath, bool testMode, bool managed = false) =>
        Path.GetFullPath(legacyPath) + (managed ? ".v3-managed" : ".v2") + (testMode ? "-test.sqlite3" : "-production.sqlite3");
    public static void Prepare(Settings cfg)
    {
        cfg.Edge.Validate(cfg);
        cfg.DatabasePath = DatabaseFor(cfg.DatabasePath, cfg.Edge.TestMode, cfg.Edge.IsManaged);
        if (cfg.Edge.TestMode) cfg.SyncEnabled = false; // never send test scans to the HTTP/MES endpoint
        AppLog.WriteLine($"[Edge] Mode={(cfg.Edge.TestMode ? "TEST" : "PRODUCTION")}; store={cfg.DatabasePath}");
    }
    public static async Task RunInputsAsync(Settings cfg, ScanStore store, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var workers = new List<Task>();
        if (cfg.ScannerProfiles.Count > 0 || cfg.Edge.PrimaryTcpEnabled) workers.Add(CollectorRunner.RunAsync(cfg, store, stop.Token));
        foreach (var d in cfg.Edge.Devices)
        {
            if (d.Kind == "serial") workers.Add(Task.Run(() => RunSerialAsync(d, cfg, store, stop.Token)));
            else if (d.Kind.StartsWith("tcp-"))
            {
                var input = new Settings { Mode = d.Kind == "tcp-listen" ? "listen" : "connect", Host = d.Endpoint,
                    Port = d.Port, DeviceId = d.DeviceId, Framing = d.Framing, IdleGapMs = cfg.IdleGapMs, ReconnectMs = cfg.ReconnectMs };
                workers.Add(CollectorRunner.RunAsync(input, store, stop.Token));
            }
        }
        if (workers.Count == 0) workers.Add(Task.Delay(Timeout.Infinite, stop.Token)); // HID is owned by the GUI message loop.
        try
        {
            var finished = await Task.WhenAny(workers);
            await finished;
            if (!stop.IsCancellationRequested) throw new InvalidOperationException("Scanner worker unexpectedly exited");
        }
        finally { stop.Cancel(); await Task.WhenAll(workers); }
    }
    static async Task RunSerialAsync(EdgeScannerProfile d, Settings cfg, ScanStore store, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var serial = new SerialPort(d.Endpoint, d.Port, Parity.None, 8, StopBits.One) { ReadTimeout = 250 };
                serial.Open();
                store.SetDeviceState(d.DeviceId, "connected");
                AppLog.WriteLine($"[Serial] Connected: {d.DeviceId} / {d.Endpoint}");
                var framer = new BarcodeFramer(d.Framing);
                byte[] bytes = new byte[2048];
                while (!token.IsCancellationRequested)
                {
                    int n;
                    try { n = serial.Read(bytes, 0, bytes.Length); }
                    catch (TimeoutException) { continue; }
                    foreach (var frame in framer.Feed(bytes.AsSpan(0, n))) store.Save(frame, d.DeviceId, d.Endpoint);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { store.SetDeviceState(d.DeviceId, "retrying"); AppLog.WriteLine($"[Serial] {d.DeviceId}: {ex.Message}"); }
            await Task.Delay(Math.Max(250, cfg.ReconnectMs), token);
        }
    }
}
public sealed partial class ScanStore
{
    public void MarkMqttDelivered(string eventId)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO mqtt_delivered(event_id, delivered_at_utc) VALUES($id,$time)";
            cmd.Parameters.AddWithValue("$id", eventId);
            cmd.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }
    public (long Pending, long Delivered) MqttCounts()
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*), (SELECT COUNT(*) FROM mqtt_delivered m JOIN scans s ON s.event_id=m.event_id) FROM scans";
            using var r = cmd.ExecuteReader(); r.Read();
            return (r.GetInt64(0) - r.GetInt64(1), r.GetInt64(1));
        }
    }
    // Only callable against an explicitly derived v2 test path, and only while workers are stopped.
    public static long ClearTestData(string legacyPath, bool managed = false)
    {
        string path = EdgeRuntime.DatabaseFor(legacyPath, true, managed);
        if (!File.Exists(path)) return 0;
        using var store = new ScanStore(path, 0, "NOREAD");
        lock (store._gate)
        {
            using var tx = store._db.BeginTransaction();
            using var cmd = store._db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM managed_receipts; DELETE FROM managed_outbox; DELETE FROM mqtt_delivered;"; cmd.ExecuteNonQuery();
            cmd.CommandText = "DELETE FROM scans;"; long count = cmd.ExecuteNonQuery();
            tx.Commit();
            store._recent.Clear();
            return count;
        }
    }
}
public static class EdgeSelfTest
{
    public static void Run()
    {
        string dir = Path.Combine(Path.GetTempPath(), "edge-test-" + Guid.NewGuid().ToString("N"));
        string legacy = Path.Combine(dir, "scans.sqlite3");
        Directory.CreateDirectory(dir);
        try
        {
            using (var old = new ScanStore(legacy, 0, "NOREAD")) old.Save("LEGACY"u8.ToArray(), "old", "test");
            foreach (bool test in new[] { true, false })
            {
                using var s = new ScanStore(EdgeRuntime.DatabaseFor(legacy,test), 0, "NOREAD");
                s.Save("PCB"u8.ToArray(), "top", "test");
                var e = s.PendingMqttBatch(10).Single(); s.MarkMqttDelivered(e.EventId);
                if (s.PendingMqttBatch(10).Count != 0 || s.PendingBatch(10).Count != 1)
                    throw new Exception("MQTT outbox must be independent of HTTP");
            }
            if (ScanStore.ClearTestData(legacy) != 1 || ScanStore.ClearTestData(legacy) != 0) throw new Exception("Test clear failed");
            using var production = new ScanStore(EdgeRuntime.DatabaseFor(legacy,false), 0, "NOREAD");
            using var original = new ScanStore(legacy, 0, "NOREAD");
            if (production.PendingBatch(10).Count != 1 || original.PendingBatch(10).Count != 1) throw new Exception("Production or legacy data changed");
            Console.WriteLine("EDGE SELFTEST PASS: isolated databases, MQTT queue, safe test clear");
        }
        finally { try { Directory.Delete(dir,true); } catch (IOException) {} }
    }
}
