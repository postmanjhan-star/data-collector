using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private EdgeOptions? _edge;
    private Settings? _activeEdgeConfig;
    private RawKeyboardWindow? _rawKeyboard;
    private readonly Button _edgeSettingsButton = MButton("MQTT 連線設定", BlueModern, true);
    private readonly Button _edgeDevicesButton = MButton("USB / 額外設備管理", BlueModern, true);
    private readonly Button _sodaEnrollButton = MButton("SODA 設備註冊", BlueModern, false);

    private bool CanConfigureEdge => _collectorCts is null && _simulatorCts is null &&
        !_stopping && !_maintenanceBusy && !_receiverProbeBusy;

    private void ResumeAfterMqttSetup()
    {
        if (!_pendingMqttSetup || _edge?.MqttEnabled != true) return;
        // Start after the settings dialog has released the collector mutex.
        BeginInvoke((Action)(() =>
        {
            if (_pendingMqttSetup && CanMaintainData && !_editingStation)
                StartCollector(useSaved: true);
        }));
    }

    private void ShowSodaEnrollment()
    {
        if (!CanConfigureEdge) return;
        using var guard = new Mutex(false, "HF811Collector-Collector", out bool first);
        if (!first) { MessageBox.Show(this, "請先停止另一個 Collector。"); return; }
        try
        {
            var draft = ReadForm();
            var cfg = draft.ToCore();
            using var dialog = new SodaEnrollmentDialog(cfg);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.EnrolledEdge is null || dialog.Result is null) return;
            if (!dialog.EnrolledEdge.TestMode && MessageBox.Show(this, "這是正式環境註冊碼。確認切換至正式資料庫與設備身分？", "正式模式確認", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var previous = _edge;
            bool previousSync = _syncEnabled.Checked;
            _edge = dialog.EnrolledEdge;
            _syncEnabled.Checked = false;
            bool saved = false;
            try
            {
                saved = SaveSettings(false);
            }
            finally { if (!saved) { _edge = previous; _syncEnabled.Checked = previousSync; } }
            if (!saved) { MessageBox.Show(this, "本機設定未儲存；舊密碼已保留。請由 SODA 重新簽發註冊碼。"); return; }
            ResetScanFeed();
            ApplyEnvironmentSettings();
            UpdateButtons();
            RefreshTransportHint();
            ResumeAfterMqttSetup();
            AppendLog($"[SODA] 已透過 Enrollment Code 完成自動納管（{dialog.EnrolledEdge.MqttUsername} @ {dialog.EnrolledEdge.MqttHost}:{dialog.EnrolledEdge.MqttPort}）。");
        }
        catch (Exception ex) { ReportError("SODA 設備註冊失敗", ex); }
    }

    private void ShowConnectionDiagnostics()
    {
        if (!CanConfigureEdge) { MessageBox.Show(this, "請先停止 Collector 與模擬掃描，避免 Broker 踢除相同帳號的現行連線。"); return; }
        using var guard = new Mutex(false, "HF811Collector-Collector", out bool first);
        if (!first) { MessageBox.Show(this, "另一個 Collector 正在運作，請先停止。"); return; }
        try
        {
            var draft = ReadForm();
            var cfg = draft.ToCore();
            using var dialog = new ConnectionDiagnosticsDialog(cfg);
            dialog.ShowDialog(this);
        }
        catch (Exception ex) { ReportError("無法啟動連線診斷精靈", ex); }
    }

    private void ShowEdgeSettings(bool devicesOnly = false)
    {
        if (!CanConfigureEdge) return;
        using var guard = new Mutex(false, "HF811Collector-Collector", out bool first);
        if (!first) { MessageBox.Show(this, "另一個 Collector 正在運作，請先停止。"); return; }
        try
        {
            var draft = ReadForm();
            var cfg = draft.ToCore();
            // The dialog configures Edge MQTT separately from legacy HTTP / Shadow sync.
            cfg.SyncEnabled = false;
            using var dialog = new EdgeDialog(cfg, false, devicesOnly);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (CollectorEnvironment.Mode(dialog.Options) != CollectorEnvironment.Mode(_edge))
            {
                MessageBox.Show(this, "請先至「設定 → 進階與工具 → 收集參數與模式」套用使用模式，再設定伺服器連線。", "使用模式未套用");
                return;
            }
            var previous = _edge;
            bool previousSync = _syncEnabled.Checked;
            _edge = dialog.Options;
            if (_edge.MqttEnabled || _edge.TestMode) _syncEnabled.Checked = false;
            bool saved = false;
            try
            {
                MqttSecrets.SetConfigurationPassword(_edge, dialog.PendingPassword, dialog.ClearPassword);
                saved = SaveSettings(false);
            }
            finally { if (!saved) { _edge = previous; _syncEnabled.Checked = previousSync; } }
            if (!saved) return;
            ResetScanFeed();
            ApplyEnvironmentSettings();
            MessageBox.Show(this, "已儲存設備設定與 MQTT 帳密。");
            UpdateButtons();
            RefreshTransportHint();
            ResumeAfterMqttSetup();
        }
        catch (Exception ex) { ReportError("SODA 設定未完成", ex); }
    }

    private bool DisplayEdgeMqtt()
    {
        if (_store is null || _activeEdgeConfig is not { UsesEdge: true } cfg || !cfg.Edge.MqttEnabled)
            return false;
        var counts = _store.MqttCounts();
        var link = MqttTransport.ManagedStatus;
        _syncPending.Text = counts.Pending.ToString("N0");
        _syncSynced.Text = counts.Delivered.ToString("N0");
        _syncRejected.Text = "—"; // rejected or missing ACK remains pending in managed v3
        string env = cfg.Edge.TestMode ? "測試" : "正式";
        string phase = link.Phase switch {
            "ready" => "Broker / ACK 訂閱已建立",
            "waiting_ack" => "等待 SODA ACK",
            "connecting" => "連線中",
            "retry" => "等待重連 / ACK 逾時",
            _ => "尚未建立"
        };
        _overviewSync.Text = cfg.Edge.IsManaged ? env + " · " + phase : env + " · 舊版 MQTT";
        _overviewSync.ForeColor = !cfg.Edge.IsManaged ? MutedModern
            : link.Phase == "retry" ? Warning
            : link.Phase == "ready" && link.LastAckUtc.HasValue && counts.Pending == 0 ? Success : MutedModern;
        _overviewSyncDetail.Text = cfg.Edge.IsManaged
            ? $"SODA 入庫確認 {counts.Delivered:N0} / 待確認 {counts.Pending:N0}"
            : $"Broker 確認 {counts.Delivered:N0} / 待傳 {counts.Pending:N0}（非入庫）";
        var nas = _store.NasReceiptCounts();
        if (cfg.Edge.IsManaged && nas.Required > 0)
            _overviewSyncDetail.Text += $" · NAS 已收 {nas.Committed:N0} / 待確認 {nas.Pending:N0}";
        _syncStatusText.Text = _overviewSync.Text;
        _syncLastSuccess.Text = cfg.Edge.IsManaged
            ? "最近 SODA ACK：" + (link.LastAckUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "尚未收到")
            : "Broker PUBACK 不代表 SODA 入庫";
        _syncErrorText.Text = cfg.Edge.IsManaged ? "未收到有效 ACK 的資料保留待傳；不代表過站。" : "舊版 Broker 確認模式，非 SODA v3。";
        return true;
    }
}
