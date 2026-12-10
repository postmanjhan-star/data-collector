using System.Drawing;
using System.Windows.Forms;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private bool _manualSyncBusy;
    private TableLayoutPanel? _syncSettingsGrid;
    private readonly CheckBox _showLegacy = new() { Text = "顯示相容設定", AutoSize = true };
    private readonly List<(int Row, float Height)> _legacyRows = new();
    private bool _receiverProbeBusy;
    private bool _applyingSyncSettings;
    private readonly ComboBox _transportChoice = Choice("HTTPS API", "舊版 MQTT TLS（測試）", "本機 MQTT（測試）", "本機 HTTP（測試）");
    private readonly Label _transportHint = MLabel("", 9, false, MutedModern);
    private readonly CheckBox _showSecret = new() { Text = "顯示輸入中的密碼", AutoSize = true };
    private readonly CheckBox _syncEnabled = new()
    {
        Text = "啟用背景批次同步", Checked = false, Dock = DockStyle.Fill,
        ForeColor = Color.FromArgb(37, 60, 87)
    };
    private readonly TextBox _collectorId = new() { Dock = DockStyle.Fill };
    private readonly TextBox _serverUrl = new() { Dock = DockStyle.Fill };
    private readonly TextBox _serverKey = new()
    {
        Dock = DockStyle.Fill, UseSystemPasswordChar = true,
        PlaceholderText = "留空代表保留已儲存的 API 金鑰"
    };
    private readonly NumericUpDown _syncInterval = new WheelSafeNumericUpDown
    {
        Minimum = 1, Maximum = 3600, Value = 5, Dock = DockStyle.Fill
    };
    private readonly NumericUpDown _batchSize = new WheelSafeNumericUpDown
    {
        Minimum = 1, Maximum = 100, Value = 50, Dock = DockStyle.Fill
    };
    private readonly Label _serverKeyState = new()
    {
        Dock = DockStyle.Fill, ForeColor = Color.FromArgb(101, 120, 142),
        Text = "未設定帳密"
    };
    private readonly Label _syncPending = new()
    {
        Dock = DockStyle.Fill, Text = "—", Font = new Font("Segoe UI", 22, FontStyle.Bold)
    };
    private readonly Label _syncSynced = new()
    {
        Dock = DockStyle.Fill, Text = "—", Font = new Font("Segoe UI", 22, FontStyle.Bold)
    };
    private readonly Label _syncRejected = new()
    {
        Dock = DockStyle.Fill, Text = "—", Font = new Font("Segoe UI", 22, FontStyle.Bold)
    };
    private readonly Label _syncStatusText = new()
    {
        Dock = DockStyle.Fill, Text = "Collector 尚未啟動",
        AutoEllipsis = true, ForeColor = Color.FromArgb(103, 123, 144)
    };
    private readonly Label _syncLastSuccess = new()
    {
        Dock = DockStyle.Fill, Text = "最近成功同步：—",
        ForeColor = Color.FromArgb(103, 123, 144)
    };
    private readonly Label _syncErrorText = new()
    {
        Dock = DockStyle.Fill, Text = "", ForeColor = Color.FromArgb(173, 86, 48),
        AutoEllipsis = true
    };
    private readonly Button _syncNow = new() { Text = "立即同步", Enabled = false };
    private readonly Button _syncTab = NavButton("伺服器同步");
    private Panel? _syncPage;

    private Panel BuildSyncPage()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = BackColor, AutoScroll = true };
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Top, Height = 978, ColumnCount = 2, RowCount = 3
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 830));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));

        var settings = SettingsCard("伺服器連線設定", "SODA v3 / HTTPS / 舊版 MQTT Shadow");
        settings.Margin = new Padding(0, 0, 12, 7);
        var controls = SettingsGrid();
        _syncSettingsGrid = controls;
        _edgeSettingsButton.Name = "EdgeSettingsAction";
        _edgeSettingsButton.Click += (_, _) => ShowEdgeSettings();
        _sodaEnrollButton.Name = "SodaEnrollAction";
        _sodaEnrollButton.Click += (_, _) => ShowSodaEnrollment();
        AddModernField(controls, "SODA 自動註冊", _sodaEnrollButton);
        AddModernField(controls, "手動設定", _edgeSettingsButton);
        AddModernField(controls, "Collector ID", _collectorId);
        AddModernField(controls, "相容模式", _showLegacy);
        int legacyStart = controls.RowCount;
        AddModernField(controls, "舊版背景同步", _syncEnabled);
        AddModernField(controls, "傳輸方式", _transportChoice);
        AddModernField(controls, "接收端 URL", _serverUrl);
        AddModernField(controls, "API Key / MQTT 密碼", _serverKey);
        // Do not split a 49px field into two cramped rows. Each gets its own full-height field.
        _serverKeyState.Name = "CredentialState";
        _serverKeyState.TextAlign = ContentAlignment.MiddleLeft;
        _showSecret.Name = "ShowSecret";
        _showSecret.AutoSize = false;
        _showSecret.TextAlign = ContentAlignment.MiddleLeft;
        AddModernField(controls, "帳密儲存狀態", _serverKeyState, rowHeight: 68);
        AddModernField(controls, "密碼顯示", _showSecret, rowHeight: 68);
        _showSecret.CheckedChanged += (_, _) => _serverKey.UseSystemPasswordChar = !_showSecret.Checked;
        _transportChoice.SelectedIndexChanged += (_, _) => TransportChoiceChanged();
        _serverUrl.TextChanged += (_, _) => RefreshTransportHint();
        _collectorId.TextChanged += (_, _) => RefreshTransportHint();
        AddModernField(controls, "同步間隔（秒）", _syncInterval);
        AddModernField(controls, "每批最大筆數", _batchSize);
        for(int i=legacyStart;i<controls.RowCount;i++)_legacyRows.Add((i,controls.RowStyles[i].Height));
        _showLegacy.CheckedChanged += (_, _) => UpdateLegacyVisibility();
        settings.Controls.Add(controls, 0, 1);
        root.Controls.Add(settings, 0, 1);

        var status = SettingsCard("同步狀態", "僅統計伺服器已確認的紀錄");
        status.Margin = new Padding(12, 0, 0, 7);
        var stateContent = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 6 };
        stateContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 175));
        stateContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
        stateContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        stateContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        stateContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        stateContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var counters = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
        for (int i = 0; i < 3; i++) counters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        _syncPending.Name = "SyncPending"; _syncSynced.Name = "SyncSynced"; _syncRejected.Name = "SyncRejected";
        counters.Controls.Add(SyncCounter("待上傳", _syncPending, Color.FromArgb(181, 110, 31)), 0, 0);
        counters.Controls.Add(SyncCounter("已確認", _syncSynced, Color.FromArgb(24, 145, 105)), 1, 0);
        counters.Controls.Add(SyncCounter("遭拒收", _syncRejected, Color.FromArgb(178, 71, 67)), 2, 0);
        stateContent.Controls.Add(counters, 0, 0);
        _syncStatusText.Font = new Font("Microsoft JhengHei UI", 10.5f, FontStyle.Bold);
        stateContent.Controls.Add(_syncStatusText, 0, 1);
        stateContent.Controls.Add(_syncLastSuccess, 0, 2);
        stateContent.Controls.Add(_syncErrorText, 0, 3);
        var controlsRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        controlsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _syncNow.Dock = DockStyle.Fill;
        _syncNow.BackColor = BlueModern;
        _syncNow.ForeColor = Color.White;
        _syncNow.EnabledChanged += (_, _) => { _syncNow.BackColor = _syncNow.Enabled ? BlueModern : Color.FromArgb(222, 230, 231); _syncNow.ForeColor = _syncNow.Enabled ? Color.White : MutedModern; };
        _syncNow.BackColor = Color.FromArgb(222, 230, 231);
        _syncNow.ForeColor = MutedModern;
        _syncNow.FlatStyle = FlatStyle.Flat;
        _syncNow.FlatAppearance.BorderSize = 0;
        _syncNow.Click += async (_, _) => await ManualSyncAsync();
        controlsRow.Controls.Add(_syncNow, 0, 0);
        var health = MButton("連線診斷精靈", BlueModern, true);
        health.Click += async (_, _) =>
        {
            var draft = ReadForm();
            if (draft.Edge is { MqttEnabled: true }) ShowConnectionDiagnostics();
            else await TestReceiverAsync();
        };
        health.Name = "ProbeServerAction";
        health.Dock = DockStyle.Left;
        health.Width = 200;
        root.Controls.Add(health, 1, 0);
        stateContent.Controls.Add(controlsRow, 0, 4);
        status.Controls.Add(stateContent, 0, 1);
        root.Controls.Add(status, 1, 1);

        var save = MButton("儲存同步設定", BlueModern);
        save.Name = "SaveSyncAction";
        save.Click += (_, _) => SaveSettings();
        save.Dock = DockStyle.Left;
        save.Width = 190;
        root.Controls.Add(save, 0, 0);
        _transportHint.Name = "TransportHelp";
        stateContent.Controls.Add(_transportHint, 0, 5);
        var bottom = MLabel("首次啟用將補傳此 SQLite 的所有待上傳資料；SODA v3 使用獨立資料庫；舊版 MQTT Shadow 不扣料。\n離線資料會保留，只有 Soda 入庫回執才能標記已同步。", 9, false, Color.FromArgb(130, 83, 27));
        bottom.Name = "SyncWarning";
        root.SetColumnSpan(bottom, 2);
        root.Controls.Add(bottom, 0, 2);
        page.Controls.Add(root);
        _syncEnabled.CheckedChanged += (_, _) => UpdateButtons();
        return page;
    }

    private void UpdateLegacyVisibility()
    {
        if (_syncSettingsGrid is not { } grid) return;
        bool show = _showLegacy.Checked;
        grid.SuspendLayout();
        foreach(var entry in _legacyRows)
        {
            grid.RowStyles[entry.Row].Height=show?entry.Height:0;
            foreach(Control c in grid.Controls)if(grid.GetRow(c)==entry.Row)c.Visible=show;
        }
        grid.ResumeLayout(true);
    }

    private static Panel SyncCounter(string caption, Label value, Color ink)
    {
        var p = MCard();
        p.Margin = new Padding(0, 0, 6, 5);
        p.Padding = new Padding(8, 9, 8, 9);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        value.AutoSize = true;
        value.Dock = DockStyle.Top;
        value.Margin = new Padding(0, 0, 0, 6);
        value.TextAlign = ContentAlignment.MiddleCenter;
        value.ForeColor = ink;
        grid.Controls.Add(value, 0, 0);
        var t = MLabel(caption, 9, false, MutedModern);
        t.AutoSize = true;
        t.Dock = DockStyle.Top;
        t.TextAlign = ContentAlignment.MiddleCenter;
        grid.Controls.Add(t, 0, 1);
        p.Controls.Add(grid);
        return p;
    }

    private void ApplySyncSettings(CollectorOptions cfg)
    {
        _applyingSyncSettings = true;
        _syncEnabled.Checked = cfg.SyncEnabled;
        _collectorId.Text = cfg.CollectorId;
        _serverUrl.Text = cfg.ServerUrl;
        _syncInterval.Value = Math.Clamp(cfg.SyncIntervalSeconds, 1, 3600);
        _batchSize.Value = Math.Clamp(cfg.SyncBatchSize, 1, 100);
        _serverKey.Clear(); // Never expose persisted secrets as plain text in the UI.
        _showSecret.Checked = false;
        _transportChoice.SelectedIndex = cfg.ServerUrl.StartsWith("mqtts://", StringComparison.OrdinalIgnoreCase) ? 1 : cfg.ServerUrl.StartsWith("mqtt://", StringComparison.OrdinalIgnoreCase) ? 2 : cfg.ServerUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 3 : 0;
        _applyingSyncSettings = false;
        _showLegacy.Checked = cfg.Edge is not { MqttEnabled: true } && cfg.SyncEnabled;
        UpdateLegacyVisibility();
        RefreshTransportHint();
        RefreshSecretStatus();
    }

    private void RefreshSecretStatus()
    {
        _serverKeyState.Text = SyncSecrets.HasKey ? "已設定 · Windows DPAPI 加密" : "尚未設定 API Key";
    }

    private void RefreshSyncDisplay()
    {
        if (_store is null) return;
        if (DisplayEdgeMqtt()) return;
        var state = _store.GetSyncState();
        _syncPending.Text = state.Pending.ToString("N0");
        _syncSynced.Text = state.Synced.ToString("N0");
        _syncRejected.Text = state.Rejected.ToString("N0");
        _syncLastSuccess.Text = "最近入庫回執：" +
            (DateTimeOffset.TryParse(state.LastSyncedAtUtc, out var when) ? when.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "—");
        _overviewSyncDetail.Text = $"待上傳 {state.Pending:N0} / 已同步 {state.Synced:N0} / 拒收 {state.Rejected:N0}";
        if (DateTimeOffset.TryParse(state.OldestPendingUtc, out var oldest))
            _overviewSyncDetail.Text += $"\n最早待傳：{oldest.ToLocalTime():MM-dd HH:mm}";
        if (_syncAgent is null || !_syncAgent.Enabled)
        {
            _overviewSync.Text = "僅本機儲存"; _overviewSync.ForeColor = MutedModern;
            _syncStatusText.Text = "背景同步未啟用";
            _syncErrorText.Text = "";
        }
        else if (!string.IsNullOrEmpty(_syncAgent.LastError))
        {
            _overviewSync.Text = "同步異常 / 保留待上傳"; _overviewSync.ForeColor = Warning;
            _syncStatusText.Text = "同步遇到錯誤，待上傳資料保留";
            _syncErrorText.Text = _syncAgent.LastError + (_syncAgent.NextAttemptUtc is { } next ? $"\n預計重試：{next.ToLocalTime():HH:mm:ss}" : "");
        }
        else
        {
            _overviewSync.Text = _syncAgent.LastSuccessUtc is null ? (state.Pending == 0 ? "無待傳資料 / 尚未驗證回執" : "等待本次入庫回執") : (state.Pending == 0 ? "已收到回執 / 無待傳資料" : "已收到回執 / 尚有待傳");
            _overviewSync.ForeColor = _syncAgent.LastSuccessUtc is null ? MutedModern : Success;
            _syncStatusText.Text = _overviewSync.Text;
            _syncErrorText.Text = "";
        }
    }

    private async Task ManualSyncAsync()
    {
        if (_syncAgent is null || _collectorCts is null || _manualSyncBusy) return;
        _manualSyncBusy = true;
        _syncNow.Enabled = false;
        try
        {
            int count = await _syncAgent.SyncOnceAsync(_collectorCts.Token);
            RefreshSyncDisplay();
            AppendLog($"手動同步完成：伺服器確認 {count} 筆。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ReportError("手動同步失敗", ex); }
        finally { _manualSyncBusy = false; UpdateButtons(); }
    }

    private async Task TestReceiverAsync()
    {
        if (_receiverProbeBusy) return;
        _receiverProbeBusy = true;
        try
        {
            var value = ReadForm();
            if (value.Edge is { MqttEnabled: true })
            {
                if (_collectorCts != null) throw new InvalidOperationException("請先停止收集再測試 MQTT 設定");
                var cfg = value.ToCore();
                cfg.Edge.Validate(cfg);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await MqttTransport.ProbeAsync(cfg, timeout.Token);
                MessageBox.Show(this, "Broker 連線及認證成功；未發送掃碼，尚未驗證 SODA ACK。", "SODA MQTT");
                return;
            }
            ServerSyncSettings.Validate(true, value.CollectorId, value.ServerUrl,
                value.SyncIntervalSeconds, value.SyncBatchSize);
            if (MqttBatchTransport.IsMqtt(value.ServerUrl))
            {
                string password = !string.IsNullOrWhiteSpace(_serverKey.Text) ? _serverKey.Text.Trim() : SyncSecrets.Read();
                await MqttBatchTransport.ProbeAsync(value.ServerUrl, value.CollectorId, password, CancellationToken.None);
                MessageBox.Show(this, "MQTT Broker 連線及 ACK 訂閱成功；實際入庫須以掃描同步確認。", "MQTT 測試");
                return;
            }
            var endpoint = new Uri(value.ServerUrl);
            const string suffix = "/scans/batch";
            if (!endpoint.AbsolutePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("API URL 應以 /scans/batch 結尾");
            string statsUrl = endpoint.GetLeftPart(UriPartial.Authority)
                + endpoint.AbsolutePath[..^suffix.Length] + "/stats";
            string key = !string.IsNullOrWhiteSpace(_serverKey.Text)
                ? _serverKey.Text.Trim() : SyncSecrets.Read();
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(6) };
            http.DefaultRequestHeaders.Add("X-Collector-Key", key);
            using var response = await http.GetAsync(statsUrl);
            MessageBox.Show(this, response.IsSuccessStatusCode
                ? "接收伺服器連線與 API Key 驗證成功。"
                : $"伺服器回覆 HTTP {(int)response.StatusCode}，請確認 URL／API Key。",
                "Server Sync · 連線與認證測試", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { ReportError("無法連到伺服器", ex); }
        finally { _receiverProbeBusy = false; }
    }
}
