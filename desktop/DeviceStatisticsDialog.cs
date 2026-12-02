using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private void ShowDeviceStats()
    {
        using var dialog = new Form { Text = "設備連線與歷史收碼統計", Size = new Size(950, 460), StartPosition = FormStartPosition.CenterParent };
        var table = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
            AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoGenerateColumns = false
        };
        foreach (var label in new[] { "設備代號", "模式", "狀態", "總數", "有效", "重複", "NOREAD", "最後收碼 UTC" })
            table.Columns.Add(label, label);
        table.Columns[0].FillWeight = 140;
        table.Columns[7].FillWeight = 160;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, Padding = new Padding(12) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var note = new Label { Dock = DockStyle.Fill, Text = "統計依 DeviceId 分組，包含 SQLite 歷史資料。TCP Listener 狀態為監聽中，不代表實體掃描器已連線。" };
        root.Controls.Add(note, 0, 0); root.Controls.Add(table, 0, 1); dialog.Controls.Add(root);
        void Refresh()
        {
            try
            {
                var cfg = ConfigFile.Load().ToCore();
                using var offline = _store == null && File.Exists(cfg.DatabasePath)
                    ? new ScanStore(cfg.DatabasePath, cfg.DedupWindowMs, cfg.NoReadValue) : null;
                var stats = (_store ?? offline)?.StatsByDevice() ?? Array.Empty<ScanStore.DeviceStatistics>();
                var byId = stats.ToDictionary(x => x.DeviceId, StringComparer.OrdinalIgnoreCase);
                table.Rows.Clear();
                foreach (var source in cfg.Sources())
                {
                    byId.Remove(source.DeviceId, out var s);
                    table.Rows.Add(source.DeviceId, source.Mode,
                        _collectorCts == null ? "Stopped" : ScannerRuntime.Get(source.DeviceId),
                        s?.Total ?? 0, s?.Accepted ?? 0, s?.Duplicates ?? 0, s?.NoReads ?? 0, s?.LastScanUtc ?? "");
                }
                foreach (var s in byId.Values)
                    table.Rows.Add(s.DeviceId, "—", "Historical", s.Total, s.Accepted, s.Duplicates, s.NoReads, s.LastScanUtc);
            }
            catch (Exception ex) { note.Text = "無法載入統計：" + ex.Message; }
        }
        using var timer = new System.Windows.Forms.Timer { Interval = 1500 };
        timer.Tick += (_, _) => Refresh();
        dialog.Shown += (_, _) => { Refresh(); timer.Start(); };
        dialog.FormClosed += (_, _) => timer.Stop();
        dialog.ShowDialog(this);
    }
}
