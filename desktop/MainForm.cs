using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm : Form
{
    private static readonly Color BackgroundColor = Color.FromArgb(244, 247, 251);
    private static readonly Color Ink = Color.FromArgb(31, 48, 72);
    private static readonly Color Muted = Color.FromArgb(103, 122, 143);
    private static readonly Color Accent = Color.FromArgb(13, 105, 108);
    private static readonly Color Success = Color.FromArgb(23, 147, 115);
    private static readonly Color Warning = Color.FromArgb(179, 107, 22);

    private readonly TextBox _host = TextInput();
    private readonly TextBox _device = TextInput();
    private readonly TextBox _noRead = TextInput();
    private readonly TextBox _dbPath = TextInput();
    private readonly ComboBox _mode = Choice("connect", "listen");
    private readonly ComboBox _framing = Choice("lf", "crlf", "cr", "idle");
    private readonly NumericUpDown _port = Number(65535, 1);
    private readonly NumericUpDown _apiPort = Number(65535, 1);
    private readonly NumericUpDown _dedup = Number(600000);
    private readonly NumericUpDown _reconnect = Number(600000, 1);
    private readonly NumericUpDown _idleGap = Number(600000, 1);
    private readonly Button _toggle = ActionButton("繼續收集", Color.FromArgb(100, 116, 139));
    private readonly Button _simulate = ActionButton("◉  開始模擬掃描", Color.FromArgb(19, 137, 139));
    private readonly Label _status = TextLabel("● 未啟動", 11, true, Muted);
    private readonly Label _lastCode = TextLabel("尚無掃描紀錄", 11, true, Ink);
    private readonly Label _total = TextLabel("0", 22, true, Ink);
    private readonly Label _accepted = TextLabel("0", 22, true, Success);
    private readonly Label _duplicates = TextLabel("0", 22, true, Ink);
    private readonly Label _noReads = TextLabel("0", 22, true, Ink);
    private readonly TextBox _logs = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None,
        BackColor = Color.FromArgb(248, 250, 253),
        ForeColor = Ink,
        Font = new Font("Consolas", 9F),
        Dock = DockStyle.Fill,
        TabStop = false
    };

    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly bool _startHidden;

    private CancellationTokenSource? _collectorCts;
    private Task? _collectorTask;
    private ScanStore? _store;
    private SyncAgent? _syncAgent;
    private Mutex? _collectorMutex;
    private CancellationTokenSource? _simulatorCts;
    private Task? _simulatorTask;
    private bool _stopping;
    private bool _closingForReal;
    private bool _hintShown;
    private int _apiRunningPort = 8088;

    private readonly UsbStation? _previewOnly;
    private readonly ToolStripMenuItem _trayToggle = new();

    public MainForm(bool startHidden, bool layoutTest = false, UsbStation? previewOnly = null)
    {
        _startHidden = startHidden;
        _previewOnly = previewOnly;
        Text = $"SMT Data Collector {typeof(MainForm).Assembly.GetName().Version?.ToString(3)} | 產線資料採集";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(830, 660);
        Size = new Size(1030, 750);
        BackColor = BackgroundColor;
        Font = new Font("Microsoft JhengHei UI", 9.5F);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;

        BuildLayout();
        if (layoutTest)
        {
            // No real user config, log files, background workers or visible tray icon.
            _tray = new NotifyIcon();
            _timer = new System.Windows.Forms.Timer();
            Apply(new CollectorOptions());
            UpdateButtons();
            return;
        }
        _offerInitialSetup = !File.Exists(ConfigFile.PathName);
        TryLoadSettings();

        var menu = new ContextMenuStrip();
        menu.Items.Add("顯示主視窗", null, (_, _) => RestoreWindow());
        _trayToggle.Click += async (_, _) => await ToggleCollectionAsync();
        menu.Items.Add(_trayToggle);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("開啟資料與日誌", null, (_, _) => OpenDataFolder());
        menu.Items.Add("檢視狀態 API", null, (_, _) => OpenStats());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("軟體更新", null, (_, _) => { RestoreWindow(); ShowUpdateCenter(); });
        menu.Items.Add("結束程式", null, async (_, _) => await ExitApplicationAsync());

        _tray = new NotifyIcon
        {
            Icon = Icon,
            Visible = true,
            Text = "HF811 Collector · 未啟動",
            ContextMenuStrip = menu
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) RestoreWindow(); };
        _tray.DoubleClick += (_, _) => RestoreWindow();

        AppLog.MessageWritten += OnDiagnostic;
        AppLog.Initialize(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HF811Collector", "logs"));

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => RefreshCounters();
        _timer.Start();
        InitializeUpdates();
        UpdateButtons();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_updateTimer == null) return; // Layout tests never use workstation settings.
        await Task.Yield();
        if (_closingForReal || IsDisposed || !CanMaintainData) return;
        if (_previewOnly != null) { RunStation(_previewOnly, null, null); return; }
        if (await OfferStartupUpdateAsync() || _closingForReal || IsDisposed) return;
        _updateTimer.Start();
        if (!CanMaintainData || ResumeStation(startup: true)) return;
        if (_offerInitialSetup || (_edge == null && _scannerProfiles.Count == 0 &&
            !_syncEnabled.Checked && _host.Text == "127.0.0.1" && !_startHidden))
        {
            _offerInitialSetup = true;
            await ConfigureStationAsync();
            return;
        }
        // Legacy HTTP and local-only profiles have no saved launch preference.
        if (_startHidden)
        {
            Hide();
            StartCollector(useSaved: true);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closingForReal)
        {
            e.Cancel = true;
            Hide();
            if (!_hintShown)
            {
                _tray.ShowBalloonTip(2300, "HF811 Collector",
                    "主視窗已隱藏。Collector 仍在背景運作，點選右下角圖示可重新開啟。",
                    ToolTipIcon.Info);
                _hintShown = true;
            }
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        AppLog.MessageWritten -= OnDiagnostic;
        _updateLifetime.Cancel();
        _updateTimer?.Dispose();
        _timer.Stop();
        _timer.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        base.OnFormClosed(e);
    }

    private void BuildLayout() => BuildModernLayout();

    private static Panel Card() => new()
    {
        Dock = DockStyle.Fill, BackColor = Color.White,
        BorderStyle = BorderStyle.FixedSingle,
        Padding = new Padding(18, 14, 18, 14)
    };

    private static Label TextLabel(string value, float size, bool bold, Color color) => new()
    {
        Text = value, ForeColor = color,
        Font = new Font("Microsoft JhengHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        AutoSize = true, Margin = new Padding(0, 4, 0, 4)
    };

    private static TextBox TextInput() => new()
    {
        BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White,
        Font = new Font("Segoe UI", 10F), Margin = new Padding(3, 5, 3, 5)
    };

    private static ComboBox Choice(params string[] items)
    {
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 10F) };
        combo.Items.AddRange(items);
        return combo;
    }

    private static NumericUpDown Number(int maximum, int minimum = 0) => new WheelSafeNumericUpDown()
    {
        Minimum = minimum, Maximum = maximum, ThousandsSeparator = false,
        Font = new Font("Segoe UI", 10F), TextAlign = HorizontalAlignment.Right
    };

    private static Button ActionButton(string label, Color color, EventHandler? click = null)
    {
        var button = new Button
        {
            Text = label, BackColor = color, ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 7, 10, 7), Margin = new Padding(0, 0, 8, 0),
            Cursor = Cursors.Hand, Font = new Font("Microsoft JhengHei UI", 9.5F, FontStyle.Bold)
        };
        button.FlatAppearance.BorderSize = 0;
        if (click != null) button.Click += click;
        return button;
    }

    private static Panel Counter(string caption, Label value)
    {
        var card = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(248, 250, 253), Margin = new Padding(2, 0, 5, 9) };
        var stack = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        stack.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        stack.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        value.Dock = DockStyle.Fill;
        value.TextAlign = ContentAlignment.BottomCenter;
        stack.Controls.Add(value, 0, 0);
        var text = TextLabel(caption, 9, false, Muted);
        text.Dock = DockStyle.Fill;
        text.TextAlign = ContentAlignment.TopCenter;
        stack.Controls.Add(text, 0, 1);
        card.Controls.Add(stack);
        return card;
    }

    private static void AddField(TableLayoutPanel layout, string caption, Control field)
    {
        int row = layout.RowCount++;
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        var label = TextLabel(caption, 9, false, Ink);
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        layout.Controls.Add(label, 0, row);
        field.Dock = DockStyle.Fill;
        field.Margin = new Padding(3, 6, 2, 6);
        layout.Controls.Add(field, 1, row);
    }

    private void TryLoadSettings()
    {
        try { Apply(ConfigFile.Load()); }
        catch (Exception ex)
        {
            _offerInitialSetup = true;
            Apply(new CollectorOptions());
            _logs.AppendText("無法讀取既有設定：" + ex.Message + Environment.NewLine +
                "已在介面載入預設參數，請確認後儲存。" + Environment.NewLine);
        }
    }

    private void Apply(CollectorOptions cfg)
    {
        ResetScanFeed();
        _edge = cfg.Edge;
        _stationPage = cfg.SmtStationPage;
        _scannerProfiles = cfg.ScannerProfiles.ToList();
        RefreshScannerProfiles();
        _mode.SelectedItem = cfg.Mode;
        _framing.SelectedItem = cfg.Framing;
        _host.Text = cfg.Host;
        _device.Text = cfg.DeviceId;
        _noRead.Text = cfg.NoReadValue;
        _dbPath.Text = cfg.DatabasePath;
        _port.Value = Math.Clamp(cfg.Port, 1, 65535);
        _apiPort.Value = Math.Clamp(cfg.ApiPort, 1, 65535);
        _dedup.Value = Math.Clamp(cfg.DedupWindowMs, 0, 600000);
        _reconnect.Value = Math.Clamp(cfg.ReconnectMs, 1, 600000);
        _idleGap.Value = Math.Clamp(cfg.IdleGapMs, 1, 600000);
        ApplySyncSettings(cfg);
        UpdateConnectionLine();
        RefreshTransportHint();
        ApplyEnvironmentSettings();
        RefreshOperatorMode();
    }

    private CollectorOptions ReadForm() => new()
    {
        ScannerProfiles = _scannerProfiles.ToList(),
        Edge = _edge,
        SmtStationPage = _stationPage,
        Mode = _mode.SelectedItem?.ToString() ?? "connect",
        Host = _host.Text.Trim(),
        Port = (int)_port.Value,
        DeviceId = _device.Text.Trim(),
        Framing = _framing.SelectedItem?.ToString() ?? "lf",
        IdleGapMs = (int)_idleGap.Value,
        ReconnectMs = (int)_reconnect.Value,
        DedupWindowMs = (int)_dedup.Value,
        NoReadValue = _noRead.Text,
        ApiPort = (int)_apiPort.Value,
        DatabasePath = _dbPath.Text.Trim(),
        SyncEnabled = _syncEnabled.Checked,
        CollectorId = _collectorId.Text.Trim(),
        ServerUrl = _serverUrl.Text.Trim(),
        SyncIntervalSeconds = (int)_syncInterval.Value,
        SyncBatchSize = (int)_batchSize.Value
    };

    private bool SaveSettings(bool notify = true)
    {
        try
        {
            var options = ReadForm();
            options.Validate();
            if (!string.IsNullOrWhiteSpace(_serverKey.Text))
            {
                SyncSecrets.Save(_serverKey.Text);
                _serverKey.Clear();
            }
            ConfigFile.Save(options);
            _offerInitialSetup = false;
            if (_collectorCts is null) ResetScanFeed();
            RefreshSecretStatus();
            if (notify)
                MessageBox.Show(_collectorCts is null
                    ? "已儲存設定。"
                    : "設定已儲存。暫停後再繼續收集即可生效。",
                    "HF811 Collector", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }
        catch (Exception ex)
        {
            ReportError("無法儲存設定", ex);
            return false;
        }
    }

    private void StartCollector(bool useSaved = false)
    {
        if (_stationActive || _collectorCts != null || _stopping || _maintenanceBusy || _closingForReal) return;
        if (!useSaved && !SaveSettings(notify: false)) return;

        try
        {
            var saved = ConfigFile.Load();
            var cfg = saved.ToCore();
            if (cfg.UsesEdge) EdgeRuntime.Prepare(cfg);
            _collectorMutex = new Mutex(false, "HF811Collector-Collector", out bool first);
            if (!first)
            {
                _collectorMutex.Dispose();
                _collectorMutex = null;
                MessageBox.Show("另一個 Collector 已在此 Windows 工作階段執行。\n請先關閉舊版 Console Collector。",
                    "已在執行", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            bool mes = !string.IsNullOrEmpty(saved.SmtStationPage) && cfg.UsesEdge && !cfg.Edge.TestMode;
            bool? mqttTest = cfg.UsesEdge && cfg.Edge.MqttEnabled ? cfg.Edge.TestMode : null;
            if (!RequestOperator(mes, mqttTest, out var operatorId)) return;
            _pendingMqttSetup = false;
            _resumeBackground = true;
            _offerInitialSetup = false;
            _store = new ScanStore(cfg.DatabasePath, cfg.DedupWindowMs, cfg.NoReadValue) { OperatorId = operatorId };
            BeginScanFeed(cfg);
            _activeDeviceIds = cfg.ScannerProfiles.Count > 0 ? cfg.ScannerProfiles.Select(s => s.DeviceId.Trim()).ToArray() : new[] { cfg.DeviceId };
            if (cfg.UsesEdge)
            {
                if (cfg.ScannerProfiles.Count == 0 && !cfg.Edge.PrimaryTcpEnabled) _activeDeviceIds = Array.Empty<string>();
                _activeDeviceIds = _activeDeviceIds.Concat(cfg.Edge.Devices.Select(d => d.DeviceId)).ToArray();
                _activeEdgeConfig = cfg;
                MqttTransport.ResetManagedStatus();
                if (cfg.Edge.Devices.Any(d => d.Kind == "hid"))
                    _rawKeyboard = new RawKeyboardWindow(cfg.Edge.Devices, (d, code) =>
                    {
                        _store?.Save(System.Text.Encoding.UTF8.GetBytes(code), d.DeviceId, d.Endpoint);
                        _store?.SetDeviceState(d.DeviceId, "detected"); // raw input observed, not continuous link health
                    });
            }
            foreach (var id in _activeDeviceIds) _store.SetDeviceState(id, "starting");
            _syncAgent = new SyncAgent(cfg, _store);
            _apiRunningPort = cfg.ApiPort;
            _collectorCts = new CancellationTokenSource();
            _stationServer = string.IsNullOrEmpty(saved.SmtStationPage) ? null :
                new SmtStationServer(saved.SmtStationPage, cfg, _store);
            var task = RunWorkersAsync(cfg, _store, _syncAgent, _collectorCts, _stationServer);
            _collectorTask = task;
            SetStatus("正在連線", Warning);
            AppendLog("Collector 已啟動，正在等待掃描器資料。");
            SwitchPage(0);
            _scanGrid.Select();
            UpdateButtons();
            _ = WatchCollectorAsync(task);
        }
        catch (Exception ex)
        {
            _stationServer = null;
            _rawKeyboard?.Dispose(); _rawKeyboard = null; _activeEdgeConfig = null;
            _collectorCts?.Dispose();
            _collectorCts = null;
            _syncAgent?.Dispose();
            _syncAgent = null;
            _store?.Dispose();
            _store = null;
            _collectorMutex?.Dispose();
            _collectorMutex = null;
            ReportError("無法啟動 Collector", ex);
            SetStatus("啟動失敗", Warning);
            UpdateButtons();
        }
    }

    private static async Task RunWorkersAsync(Settings cfg, ScanStore store, SyncAgent sync, CancellationTokenSource cts,
        SmtStationServer? station)
    {
        var stationTask = station?.RunAsync(cts.Token) ?? Task.Delay(Timeout.Infinite, cts.Token);
        Task api = LocalApi.RunAsync(store, cfg.ApiPort, cts.Token);
        Task receiver = cfg.UsesEdge ? EdgeRuntime.RunInputsAsync(cfg, store, cts.Token) : CollectorRunner.RunAsync(cfg, store, cts.Token);
        Task mqtt = MqttTransport.RunAsync(cfg, store, cts.Token);
        Task uploader = sync.RunAsync(cts.Token);
        try
        {
            var finished = await Task.WhenAny(api, receiver, uploader, mqtt, stationTask);
            if (!cts.IsCancellationRequested)
            {
                await finished;
                throw new InvalidOperationException("Collector 工作程序意外結束");
            }
        }
        finally
        {
            cts.Cancel();
            try { await Task.WhenAll(api, receiver, uploader, mqtt, stationTask); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        }
    }

    private async Task WatchCollectorAsync(Task task)
    {
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SafeUi(() => ReportError("Collector 工作程序失敗", ex)); }
        SafeUi(() => { if (ReferenceEquals(_collectorTask, task)) _ = StopCollectorAsync(); });
    }

    private async Task StopCollectorAsync()
    {
        if (_stopping || _collectorCts is null) return;
        _stopping = true;
        UpdateButtons();
        var cts = _collectorCts;
        _rawKeyboard?.Dispose(); _rawKeyboard = null;
        cts.Cancel();
        try { if (_collectorTask != null) await _collectorTask; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppendLog("停止期間錯誤：" + ex.Message); }
        finally
        {
            _collectorTask = null;
            RefreshCounters(); // Preserve the final committed scan snapshot after workers stop.
            ClearStation();
            _syncAgent?.Dispose();
            _syncAgent = null;
            _store?.Dispose();
            _store = null;
            _collectorMutex?.Dispose();
            _collectorMutex = null;
            _collectorCts = null;
            cts.Dispose();
            _stopping = false;
            SetStatus("已暫停", Muted);
            UpdateButtons();
        }
    }

    private async Task ToggleSimulatorAsync()
    {
        if (_maintenanceBusy) return;
        if (_simulatorCts != null) { await StopSimulatorAsync(); return; }
        if (_collectorCts != null) return;
        if (_edge?.TestMode != true) { MessageBox.Show(this, "請先在設定頁套用測試模式，再使用模擬掃描。"); return; }
        if (_scannerProfiles.Count > 0)
        {
            await StartMultiSimulatorAsync();
            return;
        }
        if (_syncEnabled.Checked && MessageBox.Show(this, "模擬資料會送至設定的伺服器。只允許對隔離測試環境執行。確定繼續？", "模擬上傳確認", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        if (_host.Text.Trim() != "127.0.0.1" || _mode.SelectedItem?.ToString() != "connect")
        {
            MessageBox.Show("本機模擬掃描器使用 127.0.0.1。\n請先將連線模式設為 connect、Host 設為 127.0.0.1，再儲存設定。",
                "模擬模式設定", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _simulatorCts = new CancellationTokenSource();
        string[] args =
        {
            "--mode", "server", "--host", "127.0.0.1",
            "--port", ((int)_port.Value).ToString(),
            "--interval-ms", "200", "--repeat-every", "5",
            "--no-read-every", "10", "--delimiter", _framing.SelectedItem?.ToString() is "cr" or "crlf" or "lf"
                ? _framing.SelectedItem!.ToString()! : "lf"
        };
        var task = SimulatorRunner.RunAsync(args, _simulatorCts.Token);
        _simulatorTask = task;
        AppendLog("模擬器已啟動：持續送出 PCB 條碼，每 5 筆含重複，每 10 筆含 NOREAD。");
        UpdateButtons();
        _ = WatchSimulatorAsync(task);
    }

    private async Task WatchSimulatorAsync(Task task)
    {
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SafeUi(() => ReportError("模擬掃描器失敗（Port 可能已被占用）", ex)); }
        SafeUi(() => { _ = StopSimulatorAsync(); });
    }

    private async Task StopSimulatorAsync()
    {
        if (_simulatorCts is null) return;
        var cts = _simulatorCts;
        _simulatorCts = null;
        cts.Cancel();
        try { if (_simulatorTask != null) await _simulatorTask; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppendLog("模擬器停止：" + ex.Message); }
        _simulatorTask = null;
        cts.Dispose();
        AppendLog("模擬器已停止。");
        UpdateButtons();
    }

    private void RefreshCounters()
    {
        if (_store is null) return;
        try
        {
            using var stats = JsonDocument.Parse(JsonSerializer.Serialize(_store.Stats()));
            var r = stats.RootElement;
            _total.Text = r.GetProperty("total").GetInt64().ToString("N0");
            _accepted.Text = r.GetProperty("accepted").GetInt64().ToString("N0");
            _duplicates.Text = r.GetProperty("duplicates").GetInt64().ToString("N0");
            _noReads.Text = r.GetProperty("no_reads").GetInt64().ToString("N0");
            RefreshSyncDisplay();
            RefreshStation();
            RefreshDeviceHealth();
            RefreshScanFeed();
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            _scanDisplayError = true;
            UpdateScanScope();
            SetStatus("本機儲存查詢失敗", Warning);
        }
    }

    private void OnDiagnostic(string message)
    {
        SafeUi(() =>
        {
            AppendLog(message);

        });
    }

    private void SafeUi(Action callback)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) BeginInvoke(callback);
            else callback();
        }
        catch (InvalidOperationException) { }
    }

    private void SetStatus(string text, Color color)
    {
        _status.Text = "● " + text;
        _status.ForeColor = color;
        _tray.Text = "HF811 Collector · " + text;
    }

    private void AppendLog(string message)
    {
        var lines = _logs.Lines.ToList();
        lines.Add("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message);
        if (lines.Count > 160) lines.RemoveRange(0, lines.Count - 160);
        _logs.Lines = lines.ToArray();
        _logs.SelectionStart = _logs.TextLength;
        _logs.ScrollToCaret();
    }

    private void UpdateButtons()
    {
        bool started = _collectorCts != null;
        _toggle.Text = started ? "暫停收集" : "繼續收集";
        _toggle.Enabled = !_stopping && !_maintenanceBusy && !_editingStation && !_closingForReal;
        _trayToggle.Text = _toggle.Text;
        _trayToggle.Enabled = _toggle.Enabled;
        _maintenanceButton.Enabled = CanMaintainData;
        _simulate.Text = _simulatorCts == null ? "模擬掃描" : "停止模擬";
        _simulate.Enabled = _edge?.TestMode == true && !_stopping && !_maintenanceBusy && (!started || _simulatorCts != null);
        RefreshDiscoveryAvailability();
        _syncNow.Enabled = started && !_stopping && _syncAgent?.Enabled == true && !_manualSyncBusy;
        SetConfigurationEditable(!started && !_stopping && _simulatorCts == null);
        _edgeSettingsButton.Enabled = CanConfigureEdge;
        _edgeDevicesButton.Enabled = !_stopping && !_editingStation && _previewOnly == null;
        _setupWizardButton.Text = _stationConfigured ? "設備狀態與統計" : "快速設定精靈";
        _setupWizardButton.Enabled = _stationConfigured ? !_stopping : CanConfigureEdge;
        _sodaEnrollButton.Enabled = CanConfigureEdge;
        if (!started) { _activeDeviceIds = Array.Empty<string>(); _syncPending.Text = _syncSynced.Text = _syncRejected.Text = "—"; _syncLastSuccess.Text = "最近入庫回執：—"; _overviewSync.ForeColor = MutedModern; _overviewSync.Text = "尚未啟動"; _overviewSyncDetail.Text = "啟動後顯示 SQLite 與伺服器回執"; _syncStatusText.Text = "Collector 尚未啟動"; _syncErrorText.Text = ""; }
        RefreshEnvironmentAvailability();
        RefreshOperatorMode();
    }

    private void RestoreWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void OpenDataFolder()
    {
        try
        {
            string folder = Path.GetDirectoryName(ConfigFile.EnsureDefault())!;
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false });
        }
        catch (Exception ex) { ReportError("無法開啟資料夾", ex); }
    }

    private void OpenStats()
    {
        try
        {
            if (_stationActive) { MessageBox.Show(this, "MES 收集狀態請看主畫面。"); return; }
            int port = _collectorCts != null ? _apiRunningPort : (int)_apiPort.Value;
            Process.Start(new ProcessStartInfo("http://127.0.0.1:" + port + "/stats") { UseShellExecute = true });
        }
        catch (Exception ex) { ReportError("無法開啟狀態 API", ex); }
    }

    private void ReportError(string label, Exception ex)
    {
        AppendLog(label + "：" + ex.Message);
        if (!Visible)
            _tray.ShowBalloonTip(2600, "HF811 Collector", label + "：" + ex.Message, ToolTipIcon.Warning);
        else
            MessageBox.Show(label + "：\n" + ex.Message, "HF811 Collector",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private async Task ExitApplicationAsync()
    {
        if (_closingForReal || _editingStation || _enteringOperator || _stopping) return;
        _closingForReal = true;
        _updateLifetime.Cancel();
        _tray.Visible = false;
        await StopSimulatorAsync();
        await StopCollectorAsync();
        if (!_stopping && _collectorCts == null && _simulatorTask == null && !_maintenanceBusy &&
            !_manualSyncBusy && !_receiverProbeBusy && !_updating &&
            (_installNow || _updateMode == UpdateMode.OnExit))
            InstallAfterExit = _staged;
        Close();
    }
}
