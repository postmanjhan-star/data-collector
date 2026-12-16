namespace HF811Collector;

public sealed partial class ScanStore
{
    public bool StationConnected(string deviceId)
    {
        lock (_gate) return _deviceStates.GetValueOrDefault(deviceId) == "connected";
    }

    public sealed record StationRow(long Id, string EventId, string DeviceId, string Barcode,
        string ReceivedAtUtc, bool IsDuplicate, bool IsNoRead, string Source);

    // An existing backlog must never turn into passes on tab open or reconnect.
    public long StationCursor()
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(MAX(id),0) FROM scans";
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public List<StationRow> StationAfter(long cursor)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                SELECT id, event_id, device_id, barcode, received_at_utc, is_duplicate, is_no_read, source_address
                FROM scans WHERE id > $cursor ORDER BY id LIMIT 101
                """;
            cmd.Parameters.AddWithValue("$cursor", cursor);
            using var r = cmd.ExecuteReader();
            var rows = new List<StationRow>();
            while (r.Read()) rows.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.GetString(4), r.GetInt32(5) != 0, r.GetInt32(6) != 0, r.GetString(7)));
            return rows;
        }
    }
}
