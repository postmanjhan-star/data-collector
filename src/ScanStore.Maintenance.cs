using Microsoft.Data.Sqlite;

namespace HF811Collector;

public sealed partial class ScanStore
{
    // Local history only: preserve schema, sequence, configuration and server records.
    public long ClearScanHistory(bool discardPendingManagedTestData = false)
    {
        lock (_gate)
        {
            bool explicitTestPurge = discardPendingManagedTestData &&
                _db.DataSource.EndsWith("-test.sqlite3", StringComparison.OrdinalIgnoreCase);
            if (HasPendingManagedReceipts() && !explicitTestPurge)
                throw new InvalidOperationException("SODA 或 NAS 尚有必要收件確認未完成；請先完成同步或備份，不能清除這些事件。");
            using var tx = _db.BeginTransaction();
            using var count = _db.CreateCommand();
            count.Transaction = tx;
            count.CommandText = "SELECT COUNT(*) FROM scans";
            long total = Convert.ToInt64(count.ExecuteScalar());
            using var delete = _db.CreateCommand();
            delete.Transaction = tx;
            delete.CommandText = "DELETE FROM managed_receipts; DELETE FROM managed_outbox; DELETE FROM mqtt_delivered; DELETE FROM scans";
            delete.ExecuteNonQuery();
            tx.Commit();
            _recent.Clear();
            _sessionScans.Clear();
            _count = 0;
            return total;
        }
    }

    // SQLite online backup includes committed WAL data. Never overwrite an existing file.
    public void BackupTo(string destination)
    {
        string target = Path.GetFullPath(destination);
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException("Backup destination already exists.");
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        lock (_gate)
        {
            try
            {
                using (var backup = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = temporary, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false
                }.ToString()))
                {
                    backup.Open();
                    _db.BackupDatabase(backup);
                    using var cmd = backup.CreateCommand();
                    cmd.CommandText = "PRAGMA journal_mode=DELETE";
                    cmd.ExecuteScalar();
                    cmd.CommandText = "PRAGMA quick_check";
                    if (!string.Equals(Convert.ToString(cmd.ExecuteScalar()), "ok", StringComparison.Ordinal))
                        throw new IOException("SQLite backup integrity check failed.");
                }
                File.Move(temporary, target, overwrite: false);
            }
            finally
            {
                foreach (var path in new[] { temporary, temporary + "-wal", temporary + "-shm", temporary + "-journal" })
                    if (File.Exists(path)) File.Delete(path);
            }
        }
    }
}
