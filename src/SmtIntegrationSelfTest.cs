using System.Text;
using System.Text.Json;

namespace HF811Collector;

public static class SmtIntegrationSelfTest
{
    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    public static void Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "smt-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            VerifyImport(directory);
            VerifyReceipts(directory);
            Console.WriteLine("SMT INTEGRATION SELFTEST PASS: INI isolation, receiver receipts, immutable replay, nonblocking NAS and retention");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void VerifyImport(string directory)
    {
        const string source = """
            [server]
            host=private.example.invalid
            password=DO-NOT-COPY-THIS-SECRET
            port=3010
            [station]
            for_line=LINE-X
            station=FIRST
            [serial]
            enabled=1
            baudrate=115200
            timeout=0.1
            dedup_ms=1000
            ports=COM3:上掃,COM4:下掃
            """;
        var imported = SmtIniImporter.Parse("\uFEFF" + source, "CI-SMT");
        var cfg = imported.Configuration;
        Require(cfg.UsesEdge && cfg.Edge.TestMode && !cfg.Edge.MqttEnabled && !cfg.SyncEnabled && !cfg.Edge.PrimaryTcpEnabled, "Imported profile must be isolated and offline");
        Require(cfg.ScannerProfiles.Count == 2 && cfg.ScannerProfiles.Select(x => x.DeviceId).Distinct().Count() == 2, "Imported scanner IDs collided");
        Require(cfg.ScannerProfiles[0].Host == "COM3" && cfg.ScannerProfiles[0].Role == "top" &&
            cfg.ScannerProfiles[1].Host == "COM4" && cfg.ScannerProfiles[1].Role == "bottom", "Physical upper/lower roles lost");
        Require(cfg.ScannerProfiles.All(x => x.BaudRate == 115200 && x.Framing == "lf") && cfg.DedupWindowMs == 1000, "Serial parameters lost");
        string output = Path.Combine(directory, "imported.json");
        SmtIniImporter.WriteNew(imported, output);
        string written = File.ReadAllText(output);
        Require(!written.Contains("DO-NOT-COPY") && !written.Contains("private.example") && !written.Contains("FIRST"), "Legacy credentials or business routing leaked");
        Require(Settings.Load(output).ScannerProfiles.Count == 2, "Imported settings cannot load");
        bool blocked = false;
        try { SmtIniImporter.WriteNew(imported, output); } catch (IOException) { blocked = true; }
        Require(blocked && File.ReadAllText(output) == written, "Import overwrote existing configuration");
        foreach (string invalid in new[]
        {
            source.Replace("COM4:下掃", "COM3:下掃"), source.Replace("enabled=1", "enabled=0"),
            source.Replace("COM4:下掃", "COM4:T"), source.Replace("baudrate=115200", "baudrate=-1")
        })
        {
            blocked = false;
            try { SmtIniImporter.Parse(invalid); } catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { blocked = true; }
            Require(blocked, "Invalid import or PCB-side inference accepted");
        }
    }

    internal static string Receipt(string installation, string environment, ManagedDelivery item,
        string consumer, string result = "committed", string? hash = null) => JsonSerializer.Serialize(new
        {
            schema_version = 3, installation_id = installation, environment,
            event_id = item.EventId, payload_sha256 = hash ?? item.PayloadSha256, result, consumer_id = consumer
        });

    private static void VerifyReceipts(string directory)
    {
        string installation = Guid.NewGuid().ToString("D");
        var cfg = new Settings { CollectorId = "CI-SMT", Edge = new EdgeOptions { TestMode = true, RequireNasReceipt = true, ManagedMqtt = true } };
        string database = Path.Combine(directory, "receipts-production.sqlite3");
        IReadOnlyList<ManagedDelivery> original;
        using (var store = new ScanStore(database, 1000, "NOREAD"))
        {
            store.Save("PCB001"u8.ToArray(), "UPPER", "COM3");
            store.Save("PCB001"u8.ToArray(), "UPPER", "COM3");
            store.Save("PCB001"u8.ToArray(), "LOWER", "COM4");
            store.Save("NOREAD"u8.ToArray(), "LOWER", "COM4");
            var scans = store.PendingBatch(10);
            Require(scans.Count(x => x.IsDuplicate) == 1 && !scans[2].IsDuplicate && scans[3].IsNoRead, "Per-device duplicate or NOREAD semantics changed");
            Require(store.PrepareManagedDeliveries(cfg, installation) == 4, "Managed messages not persisted");
            var first = store.DueManagedDeliveries(10);
            Require(first.Count == 4, "Initial managed scheduling failed");
            foreach (var item in first)
            {
                store.RecordManagedAttempt(item.EventId);
                string nas = Receipt(installation, "test", item, "nas");
                Require(!ManagedProtocol.MatchesAck(nas, installation, "test", item.EventId, item.PayloadSha256), "NAS receipt masqueraded as SODA ACK");
                Require(!store.AcceptManagedReceipt(nas, "soda", installation, "test"), "NAS committed SODA state");
                Require(store.AcceptManagedReceipt(Receipt(installation, "test", item, "soda"), "soda", installation, "test"), "SODA receipt rejected");
            }
            Require(store.MqttCounts() == (0L, 4L) && store.NasReceiptCounts() == new ReceiverCounts(4, 0), "SODA and NAS states coupled");
            bool protectedPending = false;
            try { store.ClearScanHistory(discardPendingManagedTestData: true); } catch (InvalidOperationException) { protectedPending = true; }
            Require(protectedPending, "Production cleanup lost pending NAS data");
            store.Save("PCB002"u8.ToArray(), "UPPER", "COM3");
            store.PrepareManagedDeliveries(cfg, installation);
            var fresh = store.DueManagedDeliveries(5).Single(x => x.Attempts == 0);
            Require(JsonDocument.Parse(fresh.Payload).RootElement.GetProperty("scan").GetProperty("barcode").GetString() == "PCB002", "Offline NAS blocked newer events");
            Require(store.AcceptManagedReceipt(Receipt(installation, "test", fresh, "soda"), "soda", installation, "test"), "New SODA event blocked by old NAS receipt");
            original = store.DueManagedDeliveries(100, DateTimeOffset.UtcNow.AddDays(1));
            cfg.CollectorId = "LABEL-CHANGED";
            cfg.Edge.RequireNasReceipt = false;
            store.PrepareManagedDeliveries(cfg, installation);
            Require(store.DueManagedDeliveries(100, DateTimeOffset.UtcNow.AddDays(1)).Select(x => x.Payload).SequenceEqual(original.Select(x => x.Payload)), "Retry payload changed with configuration");
            Require(store.NasReceiptCounts().Required == 5, "Disabling option discarded existing NAS obligations");
        }
        using (var store = new ScanStore(database, 1000, "NOREAD"))
        {
            var restored = store.DueManagedDeliveries(100, DateTimeOffset.UtcNow.AddDays(1));
            Require(restored.SequenceEqual(original), "Frozen delivery changed after restart");
            foreach (var item in restored)
            {
                Require(!store.AcceptManagedReceipt(Receipt(installation, "production", item, "nas"), "nas", installation, "test"), "Cross-environment NAS receipt accepted");
                Require(!store.AcceptManagedReceipt(Receipt(installation, "test", item, "nas", hash: "wrong"), "nas", installation, "test"), "Wrong payload hash accepted");
                Require(!store.AcceptManagedReceipt(Receipt(installation, "test", item, "nas", "rejected"), "nas", installation, "test"), "Business rejection treated as ingestion success");
                Require(store.AcceptManagedReceipt(Receipt(installation, "test", item, "nas"), "nas", installation, "test"), "NAS receipt rejected");
                Require(store.AcceptManagedReceipt(Receipt(installation, "test", item, "nas", "duplicate"), "nas", installation, "test"), "Duplicate receipt not idempotent");
            }
            Require(store.MqttCounts() == (0L, 5L) && store.NasReceiptCounts() == new ReceiverCounts(5, 5), "Final receipt counts wrong");
            Require(store.DueManagedDeliveries(100, DateTimeOffset.UtcNow.AddDays(1)).Count == 0, "Completed events scheduled again");
            Require(store.RecentScans().All(x => x.NasRequired && x.NasDelivered && x.MqttDelivered), "UI evidence lost NAS state");
            Require(store.ClearScanHistory() == 5 && store.NasReceiptCounts().Required == 0, "Completed history cleanup failed");
        }
        using (var store = new ScanStore(Path.Combine(directory, "opt-out.sqlite3"), 0, "NOREAD"))
        {
            store.Save(Encoding.UTF8.GetBytes("SODA-ONLY"), "UPPER", "COM3");
            store.PrepareManagedDeliveries(cfg, installation);
            var item = store.DueManagedDeliveries().Single();
            Require(!item.NasRequired && store.NasReceiptCounts().Required == 0, "NAS enabled without opt-in");
            Require(!store.AcceptManagedReceipt(Receipt(installation, "test", item, "nas"), "nas", installation, "test"), "Unrequested NAS receipt accepted");
            Require(store.AcceptManagedReceipt(Receipt(installation, "test", item, "soda"), "soda", installation, "test"), "Legacy SODA-only delivery regressed");
            Require(store.DueManagedDeliveries(10, DateTimeOffset.UtcNow.AddDays(1)).Count == 0, "SODA-only event waits for NAS");
        }
    }
}
