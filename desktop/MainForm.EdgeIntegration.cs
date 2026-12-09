using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private EdgeOptions? _edge;
    private Settings? _activeEdgeConfig;
    private RawKeyboardWindow? _rawKeyboard;
    private readonly Button _edgeSettingsButton = MButton("SODA v3 / USB 設定", BlueModern, true);
    private readonly Button _sodaEnrollButton = MButton("SODA 設備註冊", BlueModern, false);

    private bool CanConfigureEdge => _collectorCts is null && _simulatorCts is null &&
        !_stopping && !_maintenanceBusy && !_receiverProbeBusy;

    private void ShowSodaEnrollment()
    {
        if (!CanConfigureEdge) return;
        try
        {
            var draft = ReadForm();
            var cfg = draft.ToCore();
            using var dialog = new SodaEnrollmentDialog(cfg);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.EnrolledEdge is null) return;
            var previous = _edge;
            bool previousSync = _syncEnabled.Checked;
            _edge = dialog.EnrolledEdge;
            _syncEnabled.Checked = false;
            if (!SaveSettings()) { _edge = previous; _syncEnabled.Checked = previousSync; }
            UpdateButtons();
            RefreshTransportHint();
            AppendLog($"[SODA] 已透過 Enrollment Code 完成自動納管（{dialog.EnrolledEdge.MqttUsername} @ {dialog.EnrolledEdge.MqttHost}:{dialog.EnrolledEdge.MqttPort}）。");
        }
        catch (Exception ex) { ReportError("SODA 設備註冊失敗", ex); }
    }

    private void ShowConnectionDiagnostics()
    {
        try
        {
            var draft = ReadForm();
            var cfg = draft.ToCore();
            using var dialog = new ConnectionDiagnosticsDialog(cfg);
            dialog.ShowDialog(this);
        }
        catch (Exception ex) { ReportError("無法啟動連線診斷精靈", ex); }
    }

    private void ShowEdgeSettings()
    {
        if (!CanConfigureEdge) return;
        try
        {
            var draft = ReadForm();
            var cfg = draft.ToCore();
            // The dialog configures Edge MQTT separately from legacy HTTP / Shadow sync.
            cfg.SyncEnabled = false;
            using var dialog = new EdgeDialog(cfg, false);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var previous = _edge;
            bool previousSync = _syncEnabled.Checked;
            _edge = dialog.Options;
            if (_edge.MqttEnabled || _edge.TestMode) _syncEnabled.Checked = false;
            if (!SaveSettings()) { _edge = previous; _syncEnabled.Checked = previousSync; }
            UpdateButtons();
            RefreshTransportHint();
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
        _overviewSync.ForeColor = cfg.Edge.IsManaged && link.LastAckUtc.HasValue ? Success : MutedModern;
        _overviewSyncDetail.Text = cfg.Edge.IsManaged
            ? $"SODA 入庫確認 {counts.Delivered:N0} / 待確認 {counts.Pending:N0}"
            : $"Broker 確認 {counts.Delivered:N0} / 待傳 {counts.Pending:N0}（非入庫）";
        _syncStatusText.Text = _overviewSync.Text;
        _syncLastSuccess.Text = cfg.Edge.IsManaged
            ? "最近 SODA ACK：" + (link.LastAckUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "尚未收到")
            : "Broker PUBACK 不代表 SODA 入庫";
        _syncErrorText.Text = cfg.Edge.IsManaged ? "未收到有效 ACK 的資料保留待傳；不代表過站。" : "舊版 Broker 確認模式，非 SODA v3。";
        return true;
    }
}
