using System.Drawing;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private readonly Button _maintenanceButton = MButton("資料維護", BlueModern, true);
    private bool _maintenanceBusy;
    private bool CanMaintainData => !_enteringOperator && !_stationActive && !_maintenanceBusy && !_stopping && !_closingForReal &&
        _collectorCts is null && _simulatorCts is null && _simulatorTask is null && !_manualSyncBusy && !_receiverProbeBusy;

    private void ShowDataMaintenance()
    {
        if (!CanMaintainData)
        {
            MessageBox.Show(this, "請先停止 Collector、模擬器與同步作業。", "資料維護");
            return;
        }
        using var lease = new Mutex(false, "HF811Collector-Collector", out bool first);
        if (!first)
        {
            MessageBox.Show(this, "另一個 Collector 正在執行，請先停止。", "資料維護",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _maintenanceBusy = true;
        UpdateButtons();
        try
        {
            using var dialog = new Form
            {
                Text = "資料維護", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(650, 400), MinimumSize = new Size(550, 390),
                Font = Font, BackColor = Color.White, MinimizeBox = false, MaximizeBox = false
            };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18),
                ColumnCount = 2, RowCount = 6 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            var heading = MLabel("僅維護目前 Windows 使用者的本機資料；使用已儲存的 SQLite 路徑。", 10, true, InkModern);
            layout.Controls.Add(heading, 0, 0); layout.SetColumnSpan(heading, 2);
            void Add(int row, string name, string description, Action<Form> run, bool destructive = false)
            {
                var button = MButton(name, destructive ? Color.FromArgb(170, 60, 55) : BlueModern, true);
                button.Click += (_, _) =>
                {
                    try { dialog.UseWaitCursor = true; run(dialog); }
                    catch (Exception ex)
                    {
                        MessageBox.Show(dialog, ex.Message, "維護操作未完成", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    finally { dialog.UseWaitCursor = false; }
                };
                layout.Controls.Add(button, 0, row);
                layout.Controls.Add(MLabel(description, 9.5f, false, InkModern), 1, row);
            }
            Add(1, "清除掃碼紀錄", "清除全部本機掃碼與其同步狀態；不影響設定、日誌或伺服器。", ClearLocalScanHistory, true);
            Add(2, "備份資料庫", "另存完整 SQLite 快照，包含尚未上傳的紀錄。", BackupLocalDatabase);
            Add(3, "清除日誌", "清除本機 Collector 日誌檔及畫面，不影響 SQLite。", ClearLocalLogs, true);
            Add(4, "恢復原廠設定", "重設設備、連線及同步設定與本機 API Key，保留資料庫和日誌。", RestoreFactorySettings, true);
            var close = MButton("關閉", BlueModern, true);
            close.DialogResult = DialogResult.Cancel;
            layout.Controls.Add(close, 1, 5);
            dialog.CancelButton = close;
            dialog.Controls.Add(layout);
            dialog.ShowDialog(this);
        }
        finally { _maintenanceBusy = false; UpdateButtons(); }
    }

    private static Settings MaintenanceSettings()
    {
        var cfg = ConfigFile.Load().ToCore();
        if (cfg.UsesEdge) EdgeRuntime.Prepare(cfg);
        return cfg;
    }

    private static bool ConfirmMaintenance(Form owner, string title, string details) =>
        MessageBox.Show(owner, details, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private static void MaintenanceInfo(Form owner, string details) =>
        MessageBox.Show(owner, details, "資料維護", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void ClearLocalScanHistory(Form owner)
    {
        var cfg = MaintenanceSettings();
        if (cfg.UsesEdge && !cfg.Edge.TestMode) { MaintenanceInfo(owner, "正式 Edge 資料禁止清除。請切換測試環境。"); return; }
        string path = Path.GetFullPath(cfg.DatabasePath);
        if (!File.Exists(path)) { MaintenanceInfo(owner, "尚無本機掃碼資料庫。"); ResetScanCounters(); return; }
        using var store = new ScanStore(path, cfg.DedupWindowMs, cfg.NoReadValue);
        var state = store.GetSyncState();
        if (state.Total == 0) { ResetScanCounters(); MaintenanceInfo(owner, "目前沒有掃碼紀錄。"); return; }
        if (!ConfirmMaintenance(owner, "確認清除本機掃碼紀錄",
            $"資料庫：{path}\n\n全部 {state.Total:N0} 筆（待上傳 {state.Pending:N0}、已同步 {state.Synced:N0}、拒收 {state.Rejected:N0}）。\n" +
            "此操作將刪除上述資料庫的掃碼與同步紀錄。Edge 模式只允許清除測試庫；舊版資料須確認用途。待上傳資料將無法再同步。\n" +
            "已入庫的伺服器紀錄不會刪除。建議先備份。確定清除？")) return;
        long count = store.ClearScanHistory(discardPendingManagedTestData: cfg.UsesEdge && cfg.Edge.TestMode);
        ResetScanCounters();
        MaintenanceInfo(owner, $"已清除 {count:N0} 筆本機掃碼紀錄。");
    }

    private void ResetScanCounters()
    {
        ResetScanFeed();
        _total.Text = _accepted.Text = _duplicates.Text = _noReads.Text = "0";
        _lastCode.Text = "尚無掃描紀錄";
        _syncPending.Text = _syncSynced.Text = _syncRejected.Text = "0";
        _syncLastSuccess.Text = "最近入庫回執：—";
        _overviewSyncDetail.Text = "本機掃碼紀錄已清除";
    }

    private void BackupLocalDatabase(Form owner)
    {
        var cfg = MaintenanceSettings();
        string path = Path.GetFullPath(cfg.DatabasePath);
        if (!File.Exists(path)) { MaintenanceInfo(owner, "尚無本機掃碼資料庫可備份。"); return; }
        using var save = new SaveFileDialog { Title = "另存 SQLite 備份（不覆寫既有檔案）",
            Filter = "SQLite 資料庫 (*.sqlite3)|*.sqlite3", DefaultExt = "sqlite3",
            FileName = $"scans-backup-{DateTime.Now:yyyyMMdd-HHmmss}.sqlite3", OverwritePrompt = true };
        if (save.ShowDialog(owner) != DialogResult.OK) return;
        using var store = new ScanStore(path, cfg.DedupWindowMs, cfg.NoReadValue);
        store.BackupTo(save.FileName);
        MaintenanceInfo(owner, "資料庫備份完成：\n" + save.FileName);
    }

    private void ClearLocalLogs(Form owner)
    {
        if (!ConfirmMaintenance(owner, "確認清除日誌", "將刪除本機 Collector 運作日誌及畫面內容。掃碼資料庫與設定不受影響。確定清除？")) return;
        int count = AppLog.ClearFiles();
        _logs.Clear();
        MaintenanceInfo(owner, $"已清除 {count:N0} 個日誌檔及畫面內容。");
    }

    private void RestoreFactorySettings(Form owner)
    {
        if (!ConfirmMaintenance(owner, "確認恢復原廠設定",
            "將重設設備、連線、資料庫路徑、同步設定及本機儲存的 API Key，並放棄尚未儲存的表單變更。\n" +
            "既有掃碼資料庫（包括自訂路徑）及日誌會保留；外部環境變數設定不受影響。\n確定恢復？")) return;
        var defaults = new CollectorOptions();
        ConfigFile.Save(defaults);
        Apply(defaults);
        if (File.Exists(SyncSecrets.SecretFile)) File.Delete(SyncSecrets.SecretFile);
        MqttSecrets.Clear();
        RefreshSecretStatus();
        _total.Text = _accepted.Text = _duplicates.Text = _noReads.Text = "—";
        _lastCode.Text = "尚未啟動";
        MaintenanceInfo(owner, "已恢復原廠設定。既有掃碼資料與日誌保留；請重新設定設備及同步參數。");
    }
}
