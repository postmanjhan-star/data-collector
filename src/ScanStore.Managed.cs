using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HF811Collector;

public sealed record ManagedDelivery(string EventId, string Payload, string PayloadSha256, int Attempts, bool NasRequired);
public sealed record ReceiverCounts(long Required, long Committed)
{
    public long Pending => Required - Committed;
}

public sealed partial class ScanStore
{
    private string? _managedOwnerId;
    private string? _managedOwnerEnvironment;
    private long _managedPreparedThrough;

    private void InitializeManagedSchema()
    {
        using var command = _db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS managed_outbox (
                event_id TEXT PRIMARY KEY,
                installation_id TEXT NOT NULL,
                environment TEXT NOT NULL,
                payload TEXT NOT NULL,
                payload_sha256 TEXT NOT NULL,
                nas_required INTEGER NOT NULL DEFAULT 0,
                attempts INTEGER NOT NULL DEFAULT 0,
                next_attempt_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_managed_outbox_due ON managed_outbox(next_attempt_utc);
            CREATE TABLE IF NOT EXISTS managed_receipts (
                event_id TEXT NOT NULL,
                consumer_id TEXT NOT NULL CHECK(consumer_id IN ('soda', 'nas')),
                result TEXT NOT NULL,
                committed_at_utc TEXT NOT NULL,
                PRIMARY KEY(event_id, consumer_id)
            );
            """;
        command.ExecuteNonQuery();
    }

    private static string ManagedTime(DateTimeOffset time) => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// Freeze the exact wire bytes before first publication. Enabling NAS applies only
    /// to not-yet-queued events; existing targets and already committed legacy rows are
    /// never silently rewritten. Turning the option off cannot discard a pending target.
    /// </summary>
    public int PrepareManagedDeliveries(Settings configuration, string installationId)
    {
        string environment = ManagedProtocol.EnvironmentOf(configuration);
        if (!Guid.TryParseExact(installationId, "D", out var id) || id == Guid.Empty)
            throw new ArgumentException("Invalid managed installation identity");
        lock (_gate)
        {
            if (_managedOwnerId is not null && (_managedOwnerId != installationId || _managedOwnerEnvironment != environment))
                throw new InvalidOperationException("Managed outbox identity cannot change while open.");
            if (_managedOwnerId is null)
            {
                using var identity = _db.CreateCommand();
                identity.CommandText = "SELECT EXISTS(SELECT 1 FROM managed_outbox WHERE installation_id<>$id OR environment<>$environment)";
                identity.Parameters.AddWithValue("$id", installationId);
                identity.Parameters.AddWithValue("$environment", environment);
                if (Convert.ToInt64(identity.ExecuteScalar()) != 0)
                    throw new InvalidOperationException("Managed outbox belongs to another installation or environment; restore its configuration.");
                _managedOwnerId = installationId;
                _managedOwnerEnvironment = environment;
            }
            var events = new List<UploadEvent>();
            long through = _managedPreparedThrough;
            using (var read = _db.CreateCommand())
            {
                read.CommandText = """
                    SELECT s.id,s.event_id,s.device_id,s.barcode,s.received_at_utc,s.raw_hex,s.source_address,s.is_duplicate,s.is_no_read,s.operator_id
                    FROM scans s
                    WHERE s.id>$after AND NOT EXISTS(SELECT 1 FROM managed_outbox o WHERE o.event_id=s.event_id)
                      AND NOT EXISTS(SELECT 1 FROM mqtt_delivered m WHERE m.event_id=s.event_id)
                    ORDER BY s.id LIMIT 256
                    """;
                read.Parameters.AddWithValue("$after", _managedPreparedThrough);
                using var rows = read.ExecuteReader();
                while (rows.Read())
                {
                    through = rows.GetInt64(0);
                    events.Add(new UploadEvent(rows.GetString(1), rows.GetString(2), rows.GetString(3),
                        rows.GetString(4), rows.GetString(5), rows.GetString(6), rows.GetInt64(7) != 0, rows.GetInt64(8) != 0,
                        rows.IsDBNull(9) ? null : rows.GetString(9)));
                }
            }
            // This in-memory cursor is only an optimization. Restart reconstructs it
            // from durable rows; no scan can be skipped because of a process crash.
            if (events.Count < 256)
            {
                using var last = _db.CreateCommand();
                last.CommandText = "SELECT COALESCE(MAX(id),0) FROM scans";
                through = Convert.ToInt64(last.ExecuteScalar());
            }
            if (events.Count == 0) { _managedPreparedThrough = through; return 0; }
            using var transaction = _db.BeginTransaction();
            foreach (var scan in events)
            {
                string payload = ManagedProtocol.Scan(configuration, installationId, scan);
                using var insert = _db.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO managed_outbox(event_id,installation_id,environment,payload,payload_sha256,nas_required,next_attempt_utc)
                    VALUES($event,$installation,$environment,$payload,$hash,$nas,$due)
                    """;
                insert.Parameters.AddWithValue("$event", scan.EventId);
                insert.Parameters.AddWithValue("$installation", installationId);
                insert.Parameters.AddWithValue("$environment", environment);
                insert.Parameters.AddWithValue("$payload", payload);
                insert.Parameters.AddWithValue("$hash", ManagedProtocol.Hash(payload));
                insert.Parameters.AddWithValue("$nas", configuration.Edge.RequireNasReceipt ? 1 : 0);
                insert.Parameters.AddWithValue("$due", ManagedTime(DateTimeOffset.UtcNow));
                insert.ExecuteNonQuery();
            }
            transaction.Commit();
            _managedPreparedThrough = through;
            return events.Count;
        }
    }

    /// <summary>
    /// Publish without waiting for an application receipt. Due retries have their own
    /// schedule; a missing NAS receipt never pins the queue head or a SODA event.
    /// A bounded retry share prevents an offline consumer monopolizing fresh traffic.
    /// </summary>
    public IReadOnlyList<ManagedDelivery> DueManagedDeliveries(int limit = 25, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            int maximum = Math.Clamp(limit, 1, 100);
            var events = new List<ManagedDelivery>();
            void Read(bool retries, int count)
            {
                if (count <= 0) return;
                using var command = _db.CreateCommand();
                command.CommandText = """
                    SELECT o.event_id,o.payload,o.payload_sha256,o.attempts,o.nas_required
                    FROM managed_outbox o
                    WHERE o.next_attempt_utc <= $now AND
                      (NOT EXISTS(SELECT 1 FROM mqtt_delivered m WHERE m.event_id=o.event_id)
                       OR (o.nas_required=1 AND NOT EXISTS(
                         SELECT 1 FROM managed_receipts r WHERE r.event_id=o.event_id AND r.consumer_id='nas')))
                    """ + (retries ? " AND o.attempts>0" : " AND o.attempts=0") + " ORDER BY o.next_attempt_utc,o.rowid LIMIT $limit";
                command.Parameters.AddWithValue("$now", ManagedTime(now ?? DateTimeOffset.UtcNow));
                command.Parameters.AddWithValue("$limit", count);
                using var rows = command.ExecuteReader();
                while (rows.Read()) events.Add(new ManagedDelivery(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetInt32(3), rows.GetInt64(4) != 0));
            }
            Read(false, Math.Max(1, maximum - maximum / 5));
            Read(true, maximum - events.Count);
            return events;
        }
    }

    public void RecordManagedAttempt(string eventId, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            using var read = _db.CreateCommand();
            read.CommandText = "SELECT attempts FROM managed_outbox WHERE event_id=$event";
            read.Parameters.AddWithValue("$event", eventId);
            object? value = read.ExecuteScalar();
            if (value is null) throw new InvalidOperationException("Managed event has not been queued");
            int attempts = Convert.ToInt32(value);
            int delay = Math.Min(60, 1 << Math.Min(6, attempts + 1));
            using var write = _db.CreateCommand();
            write.CommandText = """
                UPDATE managed_outbox SET attempts=MIN(attempts+1,1000000), next_attempt_utc=$next WHERE event_id=$event AND
                  (NOT EXISTS(SELECT 1 FROM mqtt_delivered m WHERE m.event_id=managed_outbox.event_id)
                   OR (nas_required=1 AND NOT EXISTS(SELECT 1 FROM managed_receipts r
                     WHERE r.event_id=managed_outbox.event_id AND r.consumer_id='nas')))
                """;
            write.Parameters.AddWithValue("$event", eventId);
            write.Parameters.AddWithValue("$next", ManagedTime((now ?? DateTimeOffset.UtcNow).AddSeconds(delay)));
            write.ExecuteNonQuery();
        }
    }

    public bool AcceptManagedReceipt(string json, string consumerId, string installationId, string environment)
    {
        if (consumerId is not ("soda" or "nas") || json.Length > 4096) return false;
        string eventId;
        string result;
        try
        {
            using var document = JsonDocument.Parse(json);
            eventId = document.RootElement.GetProperty("event_id").GetString() ?? "";
            result = document.RootElement.GetProperty("result").GetString() ?? "";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return false; }
        lock (_gate)
        {
            string hash;
            bool nasRequired;
            using (var read = _db.CreateCommand())
            {
                read.CommandText = "SELECT payload_sha256,nas_required FROM managed_outbox WHERE event_id=$event AND installation_id=$installation AND environment=$environment";
                read.Parameters.AddWithValue("$event", eventId);
                read.Parameters.AddWithValue("$installation", installationId);
                read.Parameters.AddWithValue("$environment", environment);
                using var row = read.ExecuteReader();
                if (!row.Read()) return false;
                hash = row.GetString(0);
                nasRequired = row.GetInt64(1) != 0;
            }
            bool valid = consumerId == "soda"
                ? ManagedProtocol.MatchesAck(json, installationId, environment, eventId, hash)
                : nasRequired && ManagedProtocol.MatchesNasReceipt(json, installationId, environment, eventId, hash);
            if (!valid) return false;
            using var transaction = _db.BeginTransaction();
            string now = ManagedTime(DateTimeOffset.UtcNow);
            using (var insert = _db.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = "INSERT OR IGNORE INTO managed_receipts(event_id,consumer_id,result,committed_at_utc) VALUES($event,$consumer,$result,$now)";
                insert.Parameters.AddWithValue("$event", eventId);
                insert.Parameters.AddWithValue("$consumer", consumerId);
                insert.Parameters.AddWithValue("$result", result);
                insert.Parameters.AddWithValue("$now", now);
                insert.ExecuteNonQuery();
            }
            if (consumerId == "soda")
            {
                using var delivered = _db.CreateCommand();
                delivered.Transaction = transaction;
                delivered.CommandText = "INSERT OR IGNORE INTO mqtt_delivered(event_id,delivered_at_utc) VALUES($event,$now)";
                delivered.Parameters.AddWithValue("$event", eventId);
                delivered.Parameters.AddWithValue("$now", now);
                delivered.ExecuteNonQuery();
            }
            using (var complete = _db.CreateCommand())
            {
                complete.Transaction = transaction;
                complete.CommandText = """
                    UPDATE managed_outbox SET next_attempt_utc='9999-12-31T23:59:59.9999999+00:00'
                    WHERE event_id=$event AND EXISTS(SELECT 1 FROM mqtt_delivered m WHERE m.event_id=managed_outbox.event_id)
                      AND (nas_required=0 OR EXISTS(SELECT 1 FROM managed_receipts r
                        WHERE r.event_id=managed_outbox.event_id AND r.consumer_id='nas'))
                    """;
                complete.Parameters.AddWithValue("$event", eventId);
                complete.ExecuteNonQuery();
            }
            transaction.Commit();
            return true;
        }
    }

    public ReceiverCounts NasReceiptCounts()
    {
        lock (_gate)
        {
            using var command = _db.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*),COALESCE(SUM(CASE WHEN r.event_id IS NOT NULL THEN 1 ELSE 0 END),0)
                FROM managed_outbox o LEFT JOIN managed_receipts r ON r.event_id=o.event_id AND r.consumer_id='nas'
                WHERE o.nas_required=1
                """;
            using var row = command.ExecuteReader();
            row.Read();
            return new ReceiverCounts(row.GetInt64(0), row.GetInt64(1));
        }
    }

    private bool HasPendingManagedReceipts()
    {
        using var command = _db.CreateCommand();
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM managed_outbox o
              WHERE NOT EXISTS(SELECT 1 FROM mqtt_delivered m WHERE m.event_id=o.event_id)
                 OR (o.nas_required=1 AND NOT EXISTS(
                   SELECT 1 FROM managed_receipts r WHERE r.event_id=o.event_id AND r.consumer_id='nas')))
            """;
        return Convert.ToInt64(command.ExecuteScalar()) != 0;
    }
}
