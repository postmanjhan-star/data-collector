using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MQTTnet.Client;

namespace HF811Collector;

public static class ManagedIdentity
{
    static readonly object Gate = new();
    public static string LoadOrCreate(string? directory = null) => Load(directory, true);
    public static string ReadExisting(string? directory = null) => Load(directory, false);
    private static string Load(string? directory, bool create)
    {
        lock (Gate)
        {
            directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HF811Collector");
            string path = Path.Combine(directory, "installation-id.txt");
            if (create && !File.Exists(path))
            {
                Directory.CreateDirectory(directory);
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, Guid.NewGuid().ToString("D"));
                    try { File.Move(temp, path); } catch (IOException) when (File.Exists(path)) { }
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            string id = File.ReadAllText(path).Trim();
            if (!Guid.TryParseExact(id, "D", out var uuid) || uuid == Guid.Empty)
                throw new InvalidDataException("Invalid installation identity; restore the original identity file rather than silently re-enrolling.");
            return uuid.ToString("D");
        }
    }
}

public static class ManagedProtocol
{
    public static bool ValidId(string? id) => id is not null && Regex.IsMatch(id, @"\A[A-Za-z0-9_.-]{1,96}\z");
    public static string EnvironmentOf(Settings cfg) => cfg.Edge.TestMode ? "test" : "production";
    public static string Root(Settings cfg, string id) => $"factory/collector/v3/{EnvironmentOf(cfg)}/{id}";
    public static string Hash(string payload) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    public static string Scan(Settings cfg, string id, UploadEvent scan) => JsonSerializer.Serialize(new
    {
        schema_version=3, installation_id=id, collector_id=cfg.CollectorId, environment=EnvironmentOf(cfg), scan
    });
    public static bool MatchesAck(string json, string id, string environment, string eventId, string hash)
        => MatchesReceipt(json, id, environment, eventId, hash, "soda");
    public static bool MatchesNasReceipt(string json, string id, string environment, string eventId, string hash)
        => MatchesReceipt(json, id, environment, eventId, hash, "nas");
    private static bool MatchesReceipt(string json, string id, string environment, string eventId, string hash, string consumerId)
    {
        if (json.Length > 4096) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            bool hasConsumer = r.TryGetProperty("consumer_id", out var consumer);
            if (consumerId == "nas" ? !hasConsumer || consumer.GetString() != "nas"
                : hasConsumer && consumer.GetString() != "soda") return false;
            return r.GetProperty("schema_version").GetInt32() == 3
                && r.GetProperty("installation_id").GetString() == id
                && r.GetProperty("environment").GetString() == environment
                && r.GetProperty("event_id").GetString() == eventId
                && r.GetProperty("payload_sha256").GetString() == hash
                && r.GetProperty("result").GetString() is "committed" or "duplicate";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException) { return false; }
    }
    public static string Inventory(Settings cfg, string id)
    {
        var devices = new List<object>();
        if (cfg.ScannerProfiles.Count > 0)
            foreach (var p in cfg.ScannerProfiles)
                devices.Add(new {device_id=p.DeviceId.Trim(), role=p.Role, kind=p.Transport, health="unknown"});
        else if (cfg.Edge.PrimaryTcpEnabled) devices.Add(new {device_id=cfg.DeviceId, role=cfg.Edge.PrimaryRole, kind="tcp-"+cfg.Mode, health="unknown"});
        foreach (var d in cfg.Edge.Devices) devices.Add(new {device_id=d.DeviceId, role=d.Role, kind=d.Kind, health="unknown"});
        return JsonSerializer.Serialize(new { schema_version=3, installation_id=id, collector_id=cfg.CollectorId,
            environment=EnvironmentOf(cfg), agent_version=typeof(ManagedProtocol).Assembly.GetName().Version?.ToString() ?? "unknown",
            devices });
    }
    public static void SelfTest()
    {
        string dir = Path.Combine(Path.GetTempPath(), "managed-edge-" + Guid.NewGuid().ToString("N"));
        try
        {
            try { ManagedIdentity.ReadExisting(dir); throw new Exception("Reading generated a new identity"); }
            catch (IOException) when (!Directory.Exists(dir)) { }
            string id = ManagedIdentity.LoadOrCreate(dir);
            if (id != ManagedIdentity.LoadOrCreate(dir) || id != ManagedIdentity.ReadExisting(dir)) throw new Exception("Identity not stable");
            var cfg = new Settings();
            string legacy = Path.Combine(dir, "scans");
            string test = EdgeRuntime.DatabaseFor(legacy, true, true);
            string prod = EdgeRuntime.DatabaseFor(legacy, false, true);
            if (test == prod || test == EdgeRuntime.DatabaseFor(legacy, true)) throw new Exception("Managed database isolation");
            // A previous shift can be offline before the managed payload is built.
            string shifts = Path.Combine(dir, "shifts.sqlite3");
            using (var old = new ScanStore(shifts, 0, "NOREAD")) old.Save("OLD"u8.ToArray(), "TOP", "test");
            using (var first = new ScanStore(shifts, 0, "NOREAD") { OperatorId = "00123" })
                first.Save("A"u8.ToArray(), "TOP", "test");
            using (var next = new ScanStore(shifts, 0, "NOREAD") { OperatorId = "B456" })
            {
                next.Save("B"u8.ToArray(), "TOP", "test");
                var events = next.PendingMqttBatch(3);
                if (!events.Select(x => x.OperatorId).SequenceEqual(new string?[] { null, "00123", "B456" }) ||
                    next.PendingBatch(3).Any(x => x.OperatorId != null) || Scan(cfg,id,events[0]).Contains("operator_id"))
                    throw new Exception("Operator isolation or legacy serialization failed");
                next.PrepareManagedDeliveries(cfg, id);
                foreach (var row in events)
                {
                    var delivery = next.DueManagedDeliveries().Single(x => x.EventId == row.EventId);
                    if (delivery.Payload != Scan(cfg, id, row) || delivery.PayloadSha256 != Hash(delivery.Payload))
                        throw new Exception("MQTT operator changed across shifts");
                }
            }
            string eventId;
            using (var store = new ScanStore(test, 0, "NOREAD"))
            {
                store.Save("PCB"u8.ToArray(), "TOP", "test");
                var scan = store.PendingMqttBatch(1).Single();
                eventId = scan.EventId;
                string hash = Hash(Scan(cfg,id,scan));
                string Receipt(string result, string eventValue, string sha) => JsonSerializer.Serialize(new {schema_version=3, installation_id=id, environment="test", event_id=eventValue, payload_sha256=sha, result});
                if (!MatchesAck(Receipt("committed",eventId,hash),id,"test",eventId,hash)
                    || !MatchesAck(Receipt("duplicate",eventId,hash),id,"test",eventId,hash)
                    || MatchesAck(Receipt("rejected",eventId,hash),id,"test",eventId,hash)
                    || MatchesAck(Receipt("committed","wrong",hash),id,"test",eventId,hash)
                    || MatchesAck(Receipt("committed",eventId,"wrong"),id,"test",eventId,hash)
                    || MatchesAck("{}",id,"test",eventId,hash))
                    throw new Exception("Invalid ACK correlation");
                if (store.PendingMqttBatch(1).Count != 1) throw new Exception("Pending event lost");
            }
            using (var store = new ScanStore(test, 0, "NOREAD"))
            {
                if (store.PendingMqttBatch(1).Single().EventId != eventId) throw new Exception("Replay identity changed");
                store.MarkMqttDelivered(eventId);
                if (store.PendingMqttBatch(1).Count != 0) throw new Exception("Receipt not persisted");
            }
            using (var store = new ScanStore(prod,0,"NOREAD")) store.Save("PROD"u8.ToArray(),"TOP","test");
            if (ScanStore.ClearTestData(legacy,true) != 1) throw new Exception("Managed test clear");
            using (var store = new ScanStore(prod,0,"NOREAD")) if (store.PendingMqttBatch(1).Count != 1) throw new Exception("Production modified");
            Console.WriteLine("MANAGED SELFTEST PASS: identity, ACK validation, retry persistence, isolated test clear");
        }
        finally { try { Directory.Delete(dir,true); } catch (IOException) {} }
    }
}

public sealed record ManagedLinkStatus(string Phase, DateTimeOffset? LastAckUtc);

public static partial class MqttTransport
{
    static ManagedLinkStatus _managedStatus = new("stopped", null);
    public static ManagedLinkStatus ManagedStatus => System.Threading.Volatile.Read(ref _managedStatus);
    public static void ResetManagedStatus() => System.Threading.Volatile.Write(ref _managedStatus, new ManagedLinkStatus("stopped", null));
    static void SetManagedStatus(string phase, bool ack = false) => System.Threading.Volatile.Write(ref _managedStatus, new ManagedLinkStatus(phase, ack ? DateTimeOffset.UtcNow : ManagedStatus.LastAckUtc));
    static Task RunManagedAsync(Settings cfg, ScanStore store, CancellationToken token) =>
        RunManagedCoreAsync(cfg, store, ManagedIdentity.LoadOrCreate(), token);

    // The option override is internal and used only by the guarded, loopback CI harness.
    // Production configuration always reaches Options(cfg), including TLS and DPAPI.
    internal static async Task RunManagedCoreAsync(Settings cfg, ScanStore store, string id,
        CancellationToken token, MqttClientOptions? testOptions = null)
    {
        if (testOptions is not null && (!cfg.Edge.TestMode ||
            !(string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("Injected MQTT connections are restricted to the test CI harness");
        string env = ManagedProtocol.EnvironmentOf(cfg), root = ManagedProtocol.Root(cfg,id);
        int failures = 0;
        // Preserve the cooldown across reconnects: a broker may disconnect a client
        // for an unauthorized NAS subscription while the legacy SODA ACL is valid.
        DateTimeOffset nextNasSubscribe = DateTimeOffset.MinValue;
        store.PrepareManagedDeliveries(cfg, id);
        ResetManagedStatus();
        while (!token.IsCancellationRequested)
        {
            SetManagedStatus("connecting");
            using var client = new MQTTnet.MqttFactory().CreateMqttClient();
            bool nasSubscribed = false;
            async Task SubscribeNasIfNeeded(CancellationToken subscriptionToken)
            {
                if (nasSubscribed || DateTimeOffset.UtcNow < nextNasSubscribe ||
                    (!cfg.Edge.RequireNasReceipt && store.NasReceiptCounts().Pending == 0)) return;
                nextNasSubscribe = DateTimeOffset.UtcNow.AddSeconds(30);
                var subscription = await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                    .WithTopicFilter(f => f.WithTopic(root+"/receipts/nas")
                        .WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce)).Build(), subscriptionToken);
                nasSubscribed = subscription.Items.Count == 1 && (int)subscription.Items.Single().ResultCode == 1;
                if (!nasSubscribed) AppLog.WriteLine("[NAS] Receipt subscription denied; NAS pending retained, SODA ingestion continues.");
            }
            Task OnReceipt(MqttApplicationMessageReceivedEventArgs args)
            {
                var message = args.ApplicationMessage;
                string? consumer = message.Topic == root + "/ack" ? "soda"
                    : message.Topic == root + "/receipts/nas" ? "nas" : null;
                if (consumer is null || message.Retain || (int)message.QualityOfServiceLevel != 1 || message.PayloadSegment.Count > 4096)
                    return Task.CompletedTask;
                try
                {
                    if (store.AcceptManagedReceipt(Encoding.UTF8.GetString(message.PayloadSegment.AsSpan()), consumer, id, env)
                        && consumer == "soda") SetManagedStatus("ready", true);
                }
                catch (Microsoft.Data.Sqlite.SqliteException)
                { AppLog.WriteLine("[MQTT] Receipt could not be persisted; event remains pending."); }
                return Task.CompletedTask;
            }
            client.ApplicationMessageReceivedAsync += OnReceipt;
            try
            {
                using (var connect = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    connect.CancelAfter(TimeSpan.FromSeconds(15));
                    var result = await client.ConnectAsync(testOptions ?? Options(cfg), connect.Token);
                    if ((int)result.ResultCode != 0) throw new IOException("Managed MQTT connect rejected");
                    var subscriptions = new MqttClientSubscribeOptionsBuilder()
                        .WithTopicFilter(f => f.WithTopic(root+"/ack").WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce));
                    var sub = await client.SubscribeAsync(subscriptions.Build(), connect.Token);
                    if (sub.Items.Count != 1 || sub.Items.Any(x => (int)x.ResultCode != 1))
                        throw new IOException("Managed receipt subscription denied");
                    await SubscribeNasIfNeeded(connect.Token);
                    await PublishAsync(client,root+"/status","online",true,connect.Token);
                    await PublishAsync(client,root+"/inventory",ManagedProtocol.Inventory(cfg,id),true,connect.Token);
                }
                SetManagedStatus("ready");
                AppLog.WriteLine($"[SODA] Managed connection ready ({env}); installation={id}");
                DateTimeOffset nextHeartbeat=DateTimeOffset.MinValue;
                while (!token.IsCancellationRequested && client.IsConnected)
                {
                    store.PrepareManagedDeliveries(cfg, id);
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(12));
                    await SubscribeNasIfNeeded(timeout.Token);
                    if (DateTimeOffset.UtcNow >= nextHeartbeat)
                    {
                        var counts=store.MqttCounts();
                        string heartbeat=JsonSerializer.Serialize(new {schema_version=3,installation_id=id,collector_id=cfg.CollectorId,
                            environment=env,observed_at_utc=DateTimeOffset.UtcNow.ToString("O"),pending=counts.Pending,committed=counts.Delivered});
                        await PublishAsync(client,root+"/heartbeat",heartbeat,false,timeout.Token);
                        nextHeartbeat=DateTimeOffset.UtcNow.AddSeconds(30);
                    }
                    foreach (var delivery in store.DueManagedDeliveries())
                    {
                        // Schedule before publishing, so crash/reconnect cannot mutate or
                        // drop an event. PUBACK never completes either consumer receipt.
                        store.RecordManagedAttempt(delivery.EventId);
                        await PublishAsync(client,root+"/scan",delivery.Payload,false,timeout.Token);
                    }
                    if (store.MqttCounts().Pending > 0) SetManagedStatus("waiting_ack");
                    failures=0;
                    await Task.Delay(100,token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) {}
            catch (Exception ex) { SetManagedStatus("retry"); failures=Math.Min(6,failures+1); AppLog.WriteLine($"[SODA] Pending retained; retry: {ex.GetType().Name}"); }
            finally
            {
                if (client.IsConnected)
                {
                    try
                    {
                        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await PublishAsync(client,root+"/status","offline",true,timeout.Token);
                        await client.DisconnectAsync(new MqttClientDisconnectOptions(),timeout.Token);
                    }
                    catch {}
                }
                client.ApplicationMessageReceivedAsync -= OnReceipt;
            }
            if (!token.IsCancellationRequested) { SetManagedStatus("retry"); await Task.Delay(TimeSpan.FromSeconds(Math.Min(60,1<<failures)),token); }
            else SetManagedStatus("stopped");
        }
    }
}
