using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace HF811Collector;

public static class RecentScansSelfTest
{
    public static void Run()
    {
        string folder = Path.Combine(Path.GetTempPath(), "hf811-recent-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "scans.sqlite3");
        try
        {
            string upperId, lowerId, duplicateId;
            using (var store = new ScanStore(path, 60000, "NOREAD"))
            {
                Check(store.RecentScans().Count == 0, "Empty store must have no scan rows");
                store.Save("PCB-SHARED"u8.ToArray(), "UPPER", "COM3");
                store.Save("PCB-SHARED"u8.ToArray(), "LOWER", "COM4");
                store.Save("PCB-SHARED"u8.ToArray(), "UPPER", "COM3");
                store.Save("NOREAD"u8.ToArray(), "LOWER", "COM4");
                string fullBarcode = "PCB-'\"-上下-" + new string('X', 240);
                store.Save(Encoding.UTF8.GetBytes(fullBarcode), "USB-HANDHELD", "hid-device-path");

                var rows = store.RecentScans();
                Check(rows.Count == 5 && rows.Select(r => r.EventId).Distinct().Count() == 5,
                    "Every scan occurrence must retain a distinct identity");
                Check(rows.Zip(rows.Skip(1), (a, b) => a.Id > b.Id).All(v => v),
                    "Recent scans must be ordered by descending persisted ID");
                Check(rows[0].Barcode == fullBarcode && rows[0].SourceAddress == "hid-device-path",
                    "Barcode and source must be returned without truncation or rewriting");
                Check(rows.All(r => DateTimeOffset.Parse(r.ReceivedAtUtc, CultureInfo.InvariantCulture).Offset == TimeSpan.Zero),
                    "Persisted scan times must remain UTC");
                var upper = rows.Single(r => r.DeviceId == "UPPER" && !r.IsDuplicate);
                var lower = rows.Single(r => r.DeviceId == "LOWER" && !r.IsNoRead);
                var duplicate = rows.Single(r => r.IsDuplicate);
                Check(upper.Barcode == lower.Barcode && !lower.IsDuplicate &&
                    upper.SourceAddress == "COM3" && lower.SourceAddress == "COM4",
                    "The same barcode from upper and lower scanners must remain separate");
                Check(duplicate.DeviceId == "UPPER" && duplicate.Barcode == upper.Barcode &&
                    rows.Single(r => r.IsNoRead).Barcode == "NOREAD" &&
                    !rows.Single(r => r.IsNoRead).IsDuplicate,
                    "Duplicate and NOREAD flags must preserve the actual scan result");
                Check(rows.All(r => r.SyncStatus == "pending" && r.LastSyncError is null &&
                    !r.MqttDelivered && r.MqttDeliveredAtUtc is null),
                    "Saved rows must not be reported as delivered");
                upperId = upper.EventId;
                lowerId = lower.EventId;
                duplicateId = duplicate.EventId;

                var submitted = store.PendingBatch(20).Where(r =>
                    r.EventId == upperId || r.EventId == lowerId || r.EventId == duplicateId).ToList();
                store.AcceptReceipt(submitted, new UploadReceipt(
                    new() { upperId }, new() { new UploadRejected(duplicateId, "test rejection") }));
                store.MarkMqttDelivered(lowerId);
                var refreshed = store.RecentScans();
                Check(refreshed.Single(r => r.EventId == upperId) is { SyncStatus: "synced", MqttDelivered: false },
                    "HTTP application receipt must not imply MQTT delivery");
                Check(refreshed.Single(r => r.EventId == lowerId) is
                    { SyncStatus: "pending", MqttDelivered: true, MqttDeliveredAtUtc: not null, LastSyncError: not null },
                    "MQTT delivery must not imply HTTP receipt or hide its pending state");
                Check(refreshed.Single(r => r.EventId == duplicateId) is
                    { SyncStatus: "rejected", LastSyncError: "test rejection", MqttDelivered: false },
                    "Per-event rejection evidence must be preserved");
                Check(rows.All(r => r.SyncStatus == "pending" && !r.MqttDelivered),
                    "A previously returned snapshot must remain stable while new receipts arrive");
                Check(store.RecentScans(2).Select(r => r.EventId).SequenceEqual(rows.Take(2).Select(r => r.EventId)),
                    "The requested limit must retain the newest rows");
                Check(store.RecentScans(1, "UPPER").Single().EventId == duplicateId &&
                    store.RecentScans(20, "LOWER").All(r => r.DeviceId == "LOWER") &&
                    store.RecentScans(20, "LOWER").Count == 2,
                    "A device filter must retain every matching scan type, newest first");
                Check(store.RecentScans(20, "' OR 1=1 --").Count == 0,
                    "A device filter must treat SQL punctuation as literal data");
            }

            using (var reopened = new ScanStore(path, 60000, "NOREAD"))
            {
                var rows = reopened.RecentScans();
                Check(rows.Count == 5 && rows.Single(r => r.EventId == upperId).SyncStatus == "synced" &&
                    rows.Single(r => r.EventId == lowerId).MqttDelivered &&
                    rows.Single(r => r.EventId == duplicateId).LastSyncError == "test rejection",
                    "Restart must retain the scan identities and delivery evidence");
            }
            CheckLimitBounds(Path.Combine(folder, "limits.sqlite3"));
            Console.WriteLine("RECENT SCANS SELFTEST PASS: identities, newest order, dual scanners, full barcodes, duplicate/NOREAD, independent receipts, bounds.");
        }
        finally
        {
            try { Directory.Delete(folder, true); }
            catch (IOException) { /* Windows AV may delay SQLite file release. */ }
        }
    }

    private static void CheckLimitBounds(string path)
    {
        using var store = new ScanStore(path, 0, "NOREAD");
        // Populate a separate bounded-query fixture without emitting hundreds of
        // diagnostic scan messages. The scan behavior is exercised above via Save.
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                WITH RECURSIVE fixture(n) AS (
                    SELECT 1 UNION ALL SELECT n + 1 FROM fixture WHERE n < 505
                )
                INSERT INTO scans(event_id, received_at_utc, device_id, barcode, raw_hex,
                                  source_address, is_duplicate, is_no_read)
                SELECT 'fixture-' || n, '2026-01-01T00:00:00.000+00:00',
                       CASE WHEN n = 1 THEN 'QUIET' ELSE 'BOUND' END,
                       'PCB-' || n, '', 'fixture', 0, 0 FROM fixture;
                """;
            cmd.ExecuteNonQuery();
        }
        Check(store.RecentScans().Count == 200, "Default snapshot must contain at most 200 scans");
        var maximum = store.RecentScans(int.MaxValue);
        Check(maximum.Count == 500 && maximum[0].Barcode == "PCB-505" && maximum[^1].Barcode == "PCB-6",
            "Maximum snapshot must clamp at 500 newest rows");
        Check(store.RecentScans(0).Single().Barcode == "PCB-505" &&
            store.RecentScans(int.MinValue).Single().Barcode == "PCB-505",
            "Invalid small limits must remain bounded to the newest row");
        Check(store.RecentScans(1, "QUIET").Single().Barcode == "PCB-1" &&
            store.RecentScans().All(r => r.DeviceId != "QUIET"),
            "An infrequent device's latest scan must remain retrievable beyond the general snapshot");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
