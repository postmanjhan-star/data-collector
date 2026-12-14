namespace HF811Collector;

/// <summary>
/// A committed local scan with independent delivery evidence. MqttDelivered means
/// Broker PUBACK for legacy Edge MQTT, or a correlated SODA receipt for managed
/// MQTT. The caller must use the active transport configuration to label it.
/// Neither delivery field establishes a production pass or material deduction.
/// </summary>
public sealed record RecentScan(
    long Id,
    string EventId,
    string ReceivedAtUtc,
    string DeviceId,
    string Barcode,
    string SourceAddress,
    bool IsDuplicate,
    bool IsNoRead,
    string SyncStatus,
    string? LastSyncError,
    bool MqttDelivered,
    string? MqttDeliveredAtUtc);

public sealed partial class ScanStore
{
    /// <summary>
    /// Returns the latest committed scans, newest first. The bounded snapshot may
    /// be filtered by the UI without querying or loading the complete history.
    /// Each row keeps its event identity, including duplicate and NOREAD scans.
    /// An optional exact device ID retrieves that device's latest scans across
    /// its history (for seeding a latest-per-device display on startup).
    /// </summary>
    public IReadOnlyList<RecentScan> RecentScans(int limit = 200, string? deviceId = null)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                SELECT s.id, s.event_id, s.received_at_utc, s.device_id, s.barcode,
                       s.source_address, s.is_duplicate, s.is_no_read,
                       s.sync_status, s.last_sync_error, m.delivered_at_utc
                FROM scans s
                LEFT JOIN mqtt_delivered m ON m.event_id = s.event_id
                WHERE $device IS NULL OR s.device_id = $device
                ORDER BY s.id DESC
                LIMIT $limit
                """;
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
            cmd.Parameters.AddWithValue("$device", (object?)deviceId ?? DBNull.Value);
            using var reader = cmd.ExecuteReader();
            var rows = new List<RecentScan>();
            while (reader.Read())
                rows.Add(new RecentScan(
                    reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), reader.GetString(5),
                    reader.GetInt64(6) != 0, reader.GetInt64(7) != 0,
                    reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9),
                    !reader.IsDBNull(10), reader.IsDBNull(10) ? null : reader.GetString(10)));
            return rows;
        }
    }
}
