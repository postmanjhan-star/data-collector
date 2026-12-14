using System.Text.Json;
using MQTTnet.Client;

namespace HF811Collector;

/// <summary>
/// Exercises the production managed sender against external SODA and NAS consumers.
/// Only the broker connection is injected, under CI + loopback + test-environment guards.
/// No persisted setting bypasses production TLS validation or Windows DPAPI.
/// </summary>
public static class ManagedMqttIntegrationTest
{
    public static async Task<int> RunAsync(string[] args, CancellationToken token)
    {
        bool ci = string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);
        if (!ci) throw new InvalidOperationException("managed-mqtt-e2e is restricted to CI");
        var uri = new Uri(SimulatorRunner.Arg(args, "--url", "mqtt://127.0.0.1:1883"));
        if (uri.Scheme != "mqtt" || !uri.IsLoopback || uri.UserInfo.Length != 0 || uri.Query.Length != 0 ||
            uri.Fragment.Length != 0 || uri.AbsolutePath is not ("" or "/"))
            throw new ArgumentException("managed-mqtt-e2e requires a loopback MQTT broker");
        string installation = SimulatorRunner.Arg(args, "--installation-id", "");
        if (!Guid.TryParseExact(installation, "D", out var installationId) || installationId == Guid.Empty || installation != installationId.ToString("D"))
            throw new ArgumentException("--installation-id must be a canonical nonempty UUID");
        string collector = SimulatorRunner.Arg(args, "--collector-id", "CI-SMT");
        if (!ManagedProtocol.ValidId(collector)) throw new ArgumentException("Invalid collector ID");
        string RequiredPath(string key)
        {
            string value = SimulatorRunner.Arg(args, key, "");
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException(key + " is required");
            string path = Path.GetFullPath(value);
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException(key + " must name a new file");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return path;
        }
        string database = RequiredPath("--database");
        string signal = RequiredPath("--nas-start-signal");
        string report = RequiredPath("--report");
        if (new[] { database, signal, report }.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3)
            throw new ArgumentException("Harness output paths must be distinct");
        int timeoutSeconds = int.Parse(SimulatorRunner.Arg(args, "--timeout-seconds", "120"));
        if (timeoutSeconds is < 30 or > 600) throw new ArgumentException("Harness timeout must be 30..600 seconds");
        string username = Environment.GetEnvironmentVariable("HF811_MQTT_TEST_USERNAME") ?? "";
        string password = Environment.GetEnvironmentVariable("HF811_MQTT_TEST_PASSWORD") ?? "";
        if (username.Length == 0 || password.Length == 0) throw new InvalidOperationException("CI MQTT credentials are required in HF811_MQTT_TEST_USERNAME/PASSWORD");
        var configuration = new Settings
        {
            CollectorId = collector,
            DatabasePath = database,
            Edge = new EdgeOptions
            {
                TestMode = true, PrimaryTcpEnabled = false, MqttEnabled = true, ManagedMqtt = true,
                RequireNasReceipt = true, MqttTls = true, MqttHost = uri.Host, MqttUsername = username
            },
            ScannerProfiles = new()
            {
                new() { DeviceId = "SC2-UPPER", Role = "top", Transport = "serial", Host = "COM3" },
                new() { DeviceId = "SC2-LOWER", Role = "bottom", Transport = "serial", Host = "COM4" }
            }
        };
        configuration.Edge.Validate(configuration);
        var options = new MqttClientOptionsBuilder().WithTcpServer(uri.Host, uri.Port > 0 ? uri.Port : 1883)
            .WithClientId(installation + "-test").WithCleanSession().WithKeepAlivePeriod(TimeSpan.FromSeconds(15))
            .WithCredentials(username, password).Build();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        CancellationTokenSource? running = null;
        Task? runtime = null;
        ScanStore? store = null;
        void Require(bool condition, string failure)
        {
            if (!condition) throw new InvalidOperationException(failure);
        }
        void Start()
        {
            running = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            runtime = MqttTransport.RunManagedCoreAsync(configuration, store!, installation, running.Token, options);
        }
        async Task Stop()
        {
            if (running is null) return;
            running.Cancel();
            try { if (runtime is not null) await runtime; }
            catch (OperationCanceledException) when (running.IsCancellationRequested) { }
            finally { running.Dispose(); running = null; runtime = null; }
        }
        async Task Wait(Func<bool> condition, string label)
        {
            while (!condition())
            {
                if (runtime?.IsCompleted == true)
                {
                    await runtime;
                    throw new InvalidOperationException("Managed sender stopped while waiting for " + label);
                }
                await Task.Delay(100, deadline.Token);
            }
        }
        try
        {
            store = new ScanStore(database, 5000, "NOREAD");
            store.Save("PCB001"u8.ToArray(), "SC2-UPPER", "serial:COM3");
            store.Save("PCB001"u8.ToArray(), "SC2-UPPER", "serial:COM3");
            store.Save("PCB001"u8.ToArray(), "SC2-LOWER", "serial:COM4");
            store.Save("NOREAD"u8.ToArray(), "SC2-LOWER", "serial:COM4");
            Start();
            await Wait(() => store.MqttCounts().Delivered == 4, "four SODA receipts with NAS offline");
            Require(store.NasReceiptCounts() == new ReceiverCounts(4, 0), "NAS must be offline in the first phase");
            store.Save("PCB002"u8.ToArray(), "SC2-UPPER", "serial:COM3");
            await Wait(() => store.MqttCounts().Delivered == 5, "new SODA event behind pending NAS receipts");
            Require(store.NasReceiptCounts() == new ReceiverCounts(5, 0), "NAS unexpectedly acknowledged before the start signal");
            var scans = store.PendingBatch(10).ToArray();
            Require(scans.Length == 5 && scans.Count(x => x.IsDuplicate) == 1 && scans.Count(x => x.IsNoRead) == 1 &&
                scans.Count(x => x.DeviceId == "SC2-UPPER") == 3 && scans.Count(x => x.DeviceId == "SC2-LOWER") == 2 &&
                !scans.Single(x => x.DeviceId == "SC2-LOWER" && x.Barcode == "PCB001").IsDuplicate,
                "Per-device duplicate or NOREAD capture failed");
            await Stop();
            var beforeRestart = store.DueManagedDeliveries(100, DateTimeOffset.UtcNow.AddDays(1)).OrderBy(x => x.EventId).ToArray();
            Require(beforeRestart.Length == 5, "Pending NAS events were dropped");
            store.Dispose();
            store = new ScanStore(database, 5000, "NOREAD");
            var afterRestart = store.DueManagedDeliveries(100, DateTimeOffset.UtcNow.AddDays(1)).OrderBy(x => x.EventId).ToArray();
            Require(afterRestart.SequenceEqual(beforeRestart) && store.MqttCounts() == (0L, 5L) && store.NasReceiptCounts() == new ReceiverCounts(5, 0),
                "Restart did not preserve exact payloads, hashes and consumer states");
            var events = afterRestart.Select(item => new
            {
                @event = scans.Single(scan => scan.EventId == item.EventId),
                payload = item.Payload, payload_sha256 = item.PayloadSha256
            }).ToArray();
            Start();
            object Result(bool complete) => new
            {
                schema_version = 1, installation_id = installation, collector_id = collector, environment = "test",
                expected_event_count = 5, events, soda_committed = store.MqttCounts().Delivered,
                nas_committed = store.NasReceiptCounts().Committed,
                assertions = new
                {
                    nas_offline_did_not_block_soda = true, restart_preserved_payloads = true,
                    per_device_duplicate_isolation = true, no_read_preserved = true, nas_receipts_complete = complete
                }
            };
            WriteNewJson(signal, Result(false));
            Console.WriteLine("MANAGED MQTT: SODA committed 5 with NAS offline; restart passed; NAS may start.");
            await Wait(() => store.NasReceiptCounts().Committed == 5, "NAS replay receipts");
            Require(store.MqttCounts() == (0L, 5L) && store.NasReceiptCounts() == new ReceiverCounts(5, 5), "Receiver receipts are incomplete");
            Require(store.DueManagedDeliveries(100, DateTimeOffset.UtcNow.AddDays(1)).Count == 0, "Fully received event remains scheduled");
            Require(store.RecentScans().All(x => x.NasRequired && x.NasDelivered && x.MqttDelivered), "Per-event UI delivery evidence is incorrect");
            await Stop();
            WriteNewJson(report, Result(true));
            Console.WriteLine("MANAGED MQTT E2E PASS: real sender, independent receipts, NAS outage, immutable restart and recovery");
            return 0;
        }
        finally
        {
            try { await Stop(); }
            finally { store?.Dispose(); }
        }
    }

    private static void WriteNewJson(string path, object value)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
