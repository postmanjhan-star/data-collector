using System.Diagnostics;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private string _stationPage = "";
    private SmtStationServer? _stationServer;
    private bool _stationActive;
    private bool _launchPending;
    private bool _stationProduction;
    private bool _editingStation;
    private bool _resumeBackground;
    private bool _pendingMqttSetup;
    private UsbStation? _stationUsb;
    private IReadOnlyList<ScannerProfile>? _stationProfiles;
    private bool _stationConfigured;
    private IReadOnlyList<ScannerProfile>? _savedStationReaders;

    // MES (including dual mode) owns the readers. MQTT-only and legacy modes
    // use config.json. Never draw the background profile over a station session.
    private IReadOnlyList<ScannerProfile> DisplayDevices() =>
        _stationActive && _stationProfiles != null ? _stationProfiles :
        _savedStationReaders ?? UnifiedDeviceModel.Read(ReadForm());

    private void SelectReaders(bool configured, IReadOnlyList<ScannerProfile>? readers)
    {
        _stationConfigured = configured;
        _savedStationReaders = readers;
        _resumeBackground = false;
        ResetScanFeed();
        UpdateConnectionLine();
        UpdateButtons();
    }
    private readonly Label _stationInfo = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true, ForeColor = BlueModern, BackColor = Color.White, Padding = new Padding(8, 0, 4, 0) };

    private bool ResumeStation(bool startup = false)
    {
        if (!StationChoices.HasSaved || _simulatorCts != null) return false;
        try
        {
            var original = ReadForm();
            var saved = StationChoices.Load(original, false, true);
            if (saved.Destination == "linked") return false;
            _stationConfigured = true;
            if (startup && !saved.ResumeOnLaunch)
            {
                SelectReaders(true, saved.PausedReaders(original));
                SetStatus("已暫停", Muted);
                return true;
            }
            if (saved.Destination == "mqtt")
            {
                CollectorBinding.RememberIds(saved.ScannerIds, UnifiedDeviceModel.Read(original));
                if (original.Edge?.MqttEnabled != true)
                {
                    _pendingMqttSetup = true;
                    SwitchPage(3);
                    SetStatus("請設定 MQTT", Warning);
                }
                else StartCollector(useSaved: true);
                return true;
            }
            if (saved.Destination is not ("mes" or "preview")) throw new InvalidDataException("無法辨識傳送目的地。");
            if (saved.Source == "USB")
                RunStation(saved.RestoreUsb(original, RawKeyboardWindow.ListKeyboards()), null, saved.MqttTestMode, saved.ScannerIds);
            else
                RunStation(null, new StationInputs(saved, saved.Destination == "mes"), saved.MqttTestMode, saved.ScannerIds);
        }
        catch (Exception error)
        {
            SelectReaders(true, Array.Empty<ScannerProfile>());
            ReportError("未恢復收集，請檢查「掃描與傳送設定」", error);
        }
        // A failed station restore must not fall back to an unrelated collector.
        return true;
    }

    private async Task ToggleCollectionAsync()
    {
        if (_enteringOperator || _stopping || _editingStation || _closingForReal || _maintenanceBusy) return;
        if (_collectorCts != null) { await StopCollectorAsync(); return; }
        if (_previewOnly != null) { RunStation(_previewOnly, null, null); return; }
        if (_simulatorCts == null && !_resumeBackground)
        {
            if (ResumeStation()) return;
            if (_offerInitialSetup) { await ConfigureStationAsync(); return; }
        }
        StartCollector();
    }

    private void RunStation(UsbStation? usb, StationInputs? inputs, bool? mqttTestMode,
        Dictionary<string, string>? scannerIds = null, Action? remember = null)
    {
        if (!CanMaintainData || (usb == null) == (inputs == null)) throw new InvalidOperationException("無法同時使用兩個收集器。");
        try
        {
            _collectorMutex = new Mutex(false, "HF811Collector-Collector", out bool first);
            if (!first) throw new InvalidOperationException("已有另一個收集器正在運作。");
            if (usb?.Endpoint is { } path && !RawKeyboardWindow.ListKeyboards().Contains(path, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("原本的 USB 掃描器未連線，請重新確認設備。");
            var mqtt = mqttTestMode.HasValue ? CollectorBinding.ForStation(ReadForm(), usb, inputs, mqttTestMode.Value, scannerIds) : null;
            var source = inputs?.Source.ToLowerInvariant() ?? "usb";
            int dedup = inputs?.Config.DedupWindowMs ?? 1500;
            bool production = inputs?.Production ?? usb!.Production;
            remember?.Invoke();
            var readers = inputs?.Config.ScannerProfiles ?? new List<ScannerProfile> {
                new() { DeviceId = usb!.Id, Role = usb.Role, Transport = "hid", Host = usb.Endpoint ?? "" }
            };
            SelectReaders(true, readers);
            _offerInitialSetup = _pendingMqttSetup = false;
            if (!RequestOperator(production, mqttTestMode, out var operatorId)) return;
            _stationProduction = production;
            _store = mqtt != null ? new ScanStore(mqtt.DatabasePath, dedup, mqtt.NoReadValue) { OperatorId = operatorId }
                : _stationProduction ? new ScanStore(Path.Combine(Path.GetDirectoryName(ConfigFile.PathName)!, "data",
                    $"smt-{source}.sqlite3"), dedup, "NOREAD") { OperatorId = operatorId } : ScanStore.Preview(dedup);
            _stationServer = inputs != null ? new SmtStationServer(inputs, _store, mqttTestMode) :
                _stationProduction || mqtt != null ? new SmtStationServer(usb!, _store, mqttTestMode) :
                new SmtStationServer(usb!.Url, usb.Id, usb.Endpoint != null, usb.Role);
            _collectorCts = new CancellationTokenSource();
            _stationUsb = usb;
            _stationActive = true;
            _activeEdgeConfig = mqtt;
            _stationProfiles = readers;
            _activeDeviceIds = _stationProfiles.Select(p => p.DeviceId).ToArray();
            if (usb?.Endpoint != null)
            {
                var scanner = new EdgeScannerProfile { Kind = "hid", Endpoint = usb.Endpoint, DeviceId = usb.Id, Framing = usb.Framing };
                _rawKeyboard = new RawKeyboardWindow(new[] { scanner }, (_, code) => ReadStationUsb(code));
            }
            MqttTransport.ResetManagedStatus();
            SwitchPage(0);
            BeginScanFeed(mqtt ?? inputs?.Config ?? new Settings());
            _launchPending = true;
            _collectorTask = StationRuntime.RunSessionAsync(_stationServer, inputs, mqtt, _store, _collectorCts.Token);
            UpdateButtons();
            RefreshCounters();
            _ = WatchCollectorAsync(_collectorTask);
        }
        catch (Exception error)
        {
            _rawKeyboard?.Dispose(); _rawKeyboard = null;
            _collectorCts?.Cancel();
            if (_collectorTask != null) _ = StopCollectorAsync();
            else
            {
                _collectorCts?.Dispose(); _collectorCts = null;
                _collectorMutex?.Dispose(); _collectorMutex = null;
                _store?.Dispose(); _store = null;
                ClearStation();
                UpdateButtons();
            }
            ReportError("無法開啟過站，請核對掃描與傳送設定", error);
        }
    }

    private void ClearStation()
    {
        _stationActive = _launchPending = false;
        _stationServer = null;
        // Keep device captions and delivery labels with the final snapshot until the feed resets.
        if (_scanSettingsSnapshot == null) _stationProfiles = null;
        _stationUsb = null;
        _activeEdgeConfig = null;
        _stationInfo.Text = "";
    }

    private void ReadStationUsb(string code)
    {
        if (_stopping || _collectorCts?.IsCancellationRequested != false || _stationUsb is not { } usb ||
            _stationServer is not { } server || _store is null) return;
        if (_activeEdgeConfig == null && !server.HasClient) return;
        code = code.Trim();
        if (code.Length is 0 or > 100 || code.Any(char.IsControl)) { SetStatus("條碼格式錯誤", Warning); return; }
        try
        {
            if (!_stationProduction && _activeEdgeConfig == null && !server.Preview(code)) return;
            _store.Save(System.Text.Encoding.UTF8.GetBytes(code), usb.Id, usb.Endpoint ?? "");
        }
        catch (Exception ex)
        {
            _collectorCts.Cancel();
            ReportError("儲存失敗，已停止收集，請核對 MES", ex);
        }
    }

    private void RefreshStation()
    {
        if (!_stationActive || _stationServer == null || _stopping || _collectorCts?.IsCancellationRequested != false) return;
        if (_stationUsb is { } usb)
        {
            bool present = usb.Endpoint == null;
            try { present |= RawKeyboardWindow.ListKeyboards().Contains(usb.Endpoint, StringComparer.OrdinalIgnoreCase); }
            catch (System.ComponentModel.Win32Exception) { }
            _store!.SetDeviceState(usb.Id, present ? "detected" : "retrying");
        }
        bool connected = _stationServer.HasClient;
        bool ready = _stationServer.IsReady;
        ShowStationLink(ready, connected);
        if (TakePageLaunch(ready, connected)) OpenStation();
    }

    private bool TakePageLaunch(bool ready, bool connected)
    {
        if (!_launchPending || !ready) return false;
        _launchPending = false;
        return !connected;
    }

    private void ShowStationLink(bool ready, bool connected)
    {
        string mode = _stationProduction ? "MES 正式" : "MES 預覽 · 不過站";
        string web = connected ? "網頁已連線" : ready ? "等待網頁連線" : "正在開啟網頁";
        string hint = connected ? _stationProduction ? "看到「正式過站中」再掃碼。" : "預覽只顯示條碼。" :
            "重開請選「設定 → 開啟 MES 網頁」。";
        string who = _store?.OperatorId is { } id ? $"工號 {id}　·　" : "";
        _stationInfo.Text = $"{who}{mode}　·　{web}　　{hint}";
    }

    private void OpenStation()
    {
        if (_stationServer is not { IsReady: true } server || _stopping) return;
        if (server.HasClient)
        {
            MessageBox.Show(this, "已有過站頁面連線。請切回該分頁，或先關閉舊分頁。", "SMT 中間站");
            return;
        }
        try { Process.Start(new ProcessStartInfo(server.LaunchUrl) { UseShellExecute = true }); }
        catch (Exception) { MessageBox.Show(this, "無法開啟預設瀏覽器，請確認 Windows 的瀏覽器設定。", "SMT 中間站"); }
    }

    private async Task ConfigureStationAsync()
    {
        if (_enteringOperator || _editingStation || _stopping || _closingForReal || _maintenanceBusy || _previewOnly != null) return;
        if (_simulatorCts != null || _manualSyncBusy || _receiverProbeBusy)
        {
            MessageBox.Show(this, "請先結束模擬或等待同步與連線測試完成。"); return;
        }
        bool resume = _collectorCts != null;
        _editingStation = true;
        try
        {
            if (resume) await StopCollectorAsync();
            if (_closingForReal || !CanConfigureEdge) return;
            using var dialog = new SmtStationDialog(ReadForm());
            DialogResult result;
            using (var guard = new Mutex(false, "HF811Collector-Collector", out bool first))
            {
                if (!first) throw new InvalidOperationException("請先關閉另一個 Collector。");
                result = dialog.ShowDialog(this);
            }
            if (result != DialogResult.OK)
            {
                if (resume && !_closingForReal)
                {
                    if (_resumeBackground) StartCollector(useSaved: true);
                    else if (!ResumeStation()) SetStatus("設定已移除，收集已暫停", Warning);
                }
                return;
            }
            if (dialog.Inputs != null || dialog.Usb != null)
            {
                RunStation(dialog.Usb, dialog.Inputs, dialog.MqttTestMode, dialog.ScannerIds, dialog.Remember);
                return;
            }
            if (dialog.Result is { } draft && CommitDeviceDraft(draft))
            {
                dialog.Remember();
                _offerInitialSetup = false;
                SelectReaders(dialog.MqttOnly, null);
                _pendingMqttSetup = dialog.MqttOnly && draft.Edge?.MqttEnabled != true;
                if (_pendingMqttSetup)
                {
                    SwitchPage(3);
                    SetStatus("請設定 MQTT", Warning);
                    return;
                }
                if (dialog.MqttOnly || !string.IsNullOrEmpty(draft.SmtStationPage)) StartCollector(useSaved: true);
            }
        }
        catch (Exception error) { ReportError("無法套用掃描與傳送設定", error); }
        finally { _editingStation = false; UpdateButtons(); }
    }
}

internal sealed class SmtStationDialog : Form
{
    private readonly CollectorOptions _original;
    private readonly StationChoices _choices;
    private string? _endpoint;
    private string _framing = "enter";
    private readonly CheckBox _mes = new() { Name = "SendMes", Text = "MES 網頁", AutoSize = true, Checked = true };
    private readonly CheckBox _soda = new() { Name = "SendMqtt", Text = "SODA（MQTT）", AutoSize = true };
    private readonly CheckBox _keepOthers = new() { Text = "保留其他類型的收集設備", Dock = DockStyle.Fill, Checked = true };
    private readonly CheckBox _autoOpen = new() { Name = "AutoOpenMes", AutoSize = true, Text = "下次輸入工號後自動開頁" };
    private readonly Label _modeTitle = new() { Text = "MES 過站模式", AutoSize = true, Margin = new Padding(0, 4, 12, 0) };
    private readonly Label _addressTitle = new();
    private readonly Label _mqttInfo = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly Button _linked = new() { Text = "舊版 COM 連動…", AutoSize = true, Name = "StationLink" };
    internal bool MqttOnly => _soda.Checked && !_mes.Checked;
    private bool Both => _soda.Checked && _mes.Checked;
    internal bool? MqttTestMode => _choices.MqttTestMode;
    internal Dictionary<string, string> ScannerIds => _choices.ScannerIds;
    private readonly ComboBox _source = Drop("StationSource", "USB", "COM", "Network");
    private const string LiveMode = "MES 正式過站 · 輸入工號後生效";
    private readonly ComboBox _mode = Drop("StationMode", "MES 預覽 · 不過站", LiveMode);
    private readonly ComboBox _usbRole = Drop("UsbRole", "一般", "上掃", "下掃");
    private readonly TextBox _page = new() { Dock = DockStyle.Fill, PlaceholderText = "http://NAS/mes/SMT/html/smt_station_collector.html" };
    private readonly Label _hint = new() { Dock = DockStyle.Fill, ForeColor = Color.Teal };
    private readonly Label _summary = new() { Dock = DockStyle.Fill };
    private readonly Label _usb = new() { AutoSize = true, Margin = new Padding(0, 7, 10, 0) };
    private readonly Button _save = new() { Text = "儲存設定", Size = new Size(202, 37) };
    private readonly Button _import = new() { Text = "載入 INI", AutoSize = true };
    private readonly Button _refreshCom = new() { Text = "重新偵測 COM", AutoSize = true };
    private readonly Button _testCom = new() { Text = "離線試掃", Name = "TestCom", AutoSize = true };
    private HashSet<string> _ports = new(StringComparer.OrdinalIgnoreCase);
    private readonly DataGridView _grid = new()
    {
        Name = "StationDevices", Dock = DockStyle.Fill, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BackgroundColor = SystemColors.Window, RowHeadersVisible = false, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, AllowUserToResizeRows = false, MultiSelect = false,
        EditMode = DataGridViewEditMode.EditOnEnter, ColumnHeadersHeight = 36, RowTemplate = { Height = 36 }
    };
    private readonly FlowLayoutPanel _usbPanel = new() { Dock = DockStyle.Fill, WrapContents = false };
    private readonly FlowLayoutPanel _toolbar = new() { Dock = DockStyle.Fill, WrapContents = false };
    private readonly TableLayoutPanel _root = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 12,
        Padding = new Padding(18), AutoScroll = true };
    private string _shown = "";
    private bool IsUsb => _shown == "USB";
    private bool Serial => _shown == "COM";
    internal UsbStation? Usb { get; private set; }
    internal StationInputs? Inputs { get; private set; }
    internal CollectorOptions? Result { get; private set; }
    internal void Remember() => _choices.Save();

    private static ComboBox Drop(string name, params string[] values)
    {
        var box = new ComboBox { Name = name, DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        box.Items.AddRange(values);
        box.SelectedIndex = 0;
        return box;
    }
    private static string LabelFor(string role) => role switch { "top" => "上掃", "bottom" => "下掃", _ => "一般" };
    private static string Role(string label) => label switch { "上掃" => "top", "下掃" => "bottom", _ => "manual" };

    internal SmtStationDialog(CollectorOptions original, bool useSaved = true)
    {
        _original = original;
        _choices = StationChoices.Load(original, false, useSaved);
        RefreshUsb();
        if (_endpoint != null && (!useSaved || !StationChoices.HasSaved) &&
            _choices.Com.Count == 0 && _original.ScannerProfiles.Count == 0) _choices.Source = "USB";
        Text = "掃描與傳送設定";
        Font = new Font("Microsoft JhengHei UI", 10);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(908, 612);
        MinimumSize = new Size(906, 480);
        Controls.Add(_root);
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 28, 46, 48, 150, 58, 28, 46, 28, 44, 48, 2, 50 })
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
        void Row(Control c, int index) => _root.Controls.Add(c, 0, index);
        TableLayoutPanel Pair(Control a, Control b)
        {
            var pair = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            pair.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            a.Dock = b.Dock = DockStyle.Fill;
            pair.Controls.Add(a, 0, 0); pair.Controls.Add(b, 1, 0);
            return pair;
        }
        Row(new Label { Text = "1　選擇掃描器", AutoSize = true, ForeColor = Color.Teal }, 0);
        _source.Dock = DockStyle.Fill;
        Row(_source, 1);
        var modeHeader = new FlowLayoutPanel { Margin = Padding.Empty, WrapContents = false };
        modeHeader.Controls.AddRange(new Control[] { _modeTitle, _autoOpen });
        _autoOpen.Checked = _choices.AutoOpen;
        _keepOthers.Checked = _choices.KeepOthers;
        Row(Pair(new Label { Text = "2　傳送目的地（可複選）", ForeColor = Color.Teal }, modeHeader), 5);
        var options = new Panel { Dock = DockStyle.Fill, Margin = new Padding(3) };
        _mode.Dock = DockStyle.Fill;
        options.Controls.AddRange(new Control[] { _mode, _keepOthers });
        var destinations = new FlowLayoutPanel { Margin = Padding.Empty, WrapContents = false };
        destinations.Controls.AddRange(new Control[] { _mes, _soda });
        Row(Pair(destinations, options), 6);
        _addressTitle.Dock = DockStyle.Fill;
        Row(_addressTitle, 7);
        _page.Text = _choices.Url;
        var address = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        address.Controls.AddRange(new Control[] { _page, _mqttInfo });
        Row(address, 8);
        _usbRole.SelectedItem = LabelFor(_choices.UsbRole);
        var detect = new Button { Text = "重新偵測", AutoSize = true };
        var pair = new Button { Text = "掃碼確認 USB", AutoSize = true };
        detect.Click += (_, _) => { RefreshUsb(); ChangeSource(); };
        pair.Click += (_, _) =>
        {
            using var dialog = new ScannerPairingDialog();
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Endpoint == null) return;
            SetUsb(dialog.Endpoint, dialog.Framing);
            ChangeSource();
            _summary.Text = "掃碼確認成功，尾碼為 " + _framing + "。請選擇下方用途。";
        };
        _usbPanel.Controls.AddRange(new Control[] { _usb, new Label { Text = "方向", AutoSize = true, Margin = new Padding(16, 7, 4, 0) }, _usbRole, detect, pair });
        var add = new Button { Text = "新增設備", AutoSize = true };
        var remove = new Button { Text = "移除選取列", AutoSize = true };
        add.Click += (_, _) => AddRow(new(true, "", "manual", Serial ? "115200" : "55256", "lf"));
        remove.Click += (_, _) => { if (_grid.CurrentRow is { } r) _grid.Rows.Remove(r); };
        _import.Click += (_, _) => ImportIni();
        _refreshCom.Click += (_, _) => { ReadRows(); BuildGrid(); };
        _testCom.Click += (_, _) =>
        {
            try
            {
                ReadRows();
                var draft = new StationChoices { Source = "COM", Com = _choices.Com };
                var inputs = new StationInputs(draft, false, forMqtt: true);
                using var test = new SerialCheckDialog(inputs.Config);
                test.ShowDialog(this);
            }
            catch (Exception error) { MessageBox.Show(this, error.Message, "無法離線試掃"); }
        };
        _toolbar.Controls.AddRange(new Control[] { add, remove, _import, _refreshCom, _testCom });
        var actions = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        actions.Controls.AddRange(new Control[] { _toolbar, _usbPanel });
        Row(actions, 2);
        Row(_grid, 3);
        Row(_summary, 4);
        Row(_hint, 9);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = "取消", Size = new Size(98, 37), DialogResult = DialogResult.Cancel };
        _save.Click += (_, _) => SaveDraft();
        buttons.Controls.AddRange(new Control[] { _save, cancel });
        _linked.Click += (_, _) => ConfigureLinked();
        buttons.Controls.Add(_linked);
        CancelButton = cancel;
        Row(buttons, 11);
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell or DataGridViewComboBoxCell)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += (_, e) =>
        {
            if (Serial && e.RowIndex >= 0 && e.ColumnIndex >= 0 && _grid.Columns.Contains("presence") &&
                _grid.Columns[e.ColumnIndex].Name is "enabled" or "address")
                ShowComState(_grid.Rows[e.RowIndex]);
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == "connection")
                ShowPeer(_grid.Rows[e.RowIndex]);
        };
        _source.SelectedItem = _choices.Source;
        if (_source.SelectedIndex < 0) _source.SelectedIndex = 0;
        _source.SelectedIndexChanged += (_, _) => ChangeSource();
        _mode.SelectedIndexChanged += (_, _) => UpdateHint();
        _mes.CheckedChanged += (_, _) => { _mode.SelectedIndex = 0; UpdateHint(); };
        _soda.CheckedChanged += (_, _) => UpdateHint();
        ChangeSource();
        _soda.Checked = _choices.Destination == "mqtt" || _choices.MqttTestMode.HasValue;
        _mes.Checked = _choices.Destination != "mqtt";
        if (_choices.Destination == "mes" && _mode.Items.Count == 2 &&
            (!IsUsb || string.Equals(_choices.UsbEndpoint, _endpoint, StringComparison.OrdinalIgnoreCase)))
            _mode.SelectedIndex = 1;
    }

    private void RefreshUsb()
    {
        IReadOnlyList<string> paths;
        try { paths = RawKeyboardWindow.ListKeyboards().Where(LocalScannerDiscovery.IsBarcodeScanner).ToList(); }
        catch (System.ComponentModel.Win32Exception) { paths = Array.Empty<string>(); }
        var saved = paths.FirstOrDefault(p => p.Equals(_choices.UsbEndpoint, StringComparison.OrdinalIgnoreCase));
        var selected = saved ?? UsbStation.UniqueScanner(paths);
        if (selected == null)
        {
            _endpoint = null;
            _usb.Text = paths.Count > 1 ? "偵測到多支，請掃碼確認" : "請接上 USB 掃描器";
            return;
        }
        var device = _original.Edge?.Devices.FirstOrDefault(d => d.Kind == "hid" &&
            d.Endpoint.Equals(selected, StringComparison.OrdinalIgnoreCase));
        SetUsb(selected, saved != null ? _choices.UsbFraming : device?.Framing);
    }

    private void SetUsb(string endpoint, string? framing)
    {
        _endpoint = endpoint;
        _framing = framing == "tab" ? "tab" : "enter";
        string id = CollectorBinding.Usb(_original, endpoint, _choices.UsbRole, _framing, ScannerIds).DeviceId;
        _usb.Text = $"2D BarCode Scanner（{id}）";
    }

    private void ChangeSource()
    {
        if (_shown != "" && !IsUsb) ReadRows();
        _shown = _source.Text;
        _choices.Source = _shown;
        _mode.SelectedIndex = 0;
        if (IsUsb && _endpoint == null)
        {
            if (_mode.Items.Count == 2) _mode.Items.RemoveAt(1);
        }
        else if (_mode.Items.Count == 1) _mode.Items.Add(LiveMode);
        _usbPanel.Visible = IsUsb;
        _toolbar.Visible = _grid.Visible = !IsUsb;
        _import.Visible = _refreshCom.Visible = _testCom.Visible = Serial;
        _root.RowStyles[3].Height = IsUsb ? 0 : 150;
        if (WindowState == FormWindowState.Normal) ClientSize = new Size(ClientSize.Width, IsUsb ? 462 : 612);

        if (!IsUsb) BuildGrid();
        _summary.Text = IsUsb ? (_endpoint == null ? "接上支援的掃描器後按「重新偵測」。多支時請按「掃碼確認 USB」。" : "已辨識，直接選擇用途即可。需要確認裝置或尾碼時，按「掃碼確認 USB」。") :
            Serial ? "只收勾選的埠。MES 與 SODA 共用同一份清單。Windows 偵測到埠後，仍需勾選啟用。" :
            "主動連線填掃描器 IP 和連接埠。監聽則填本機 IP、監聽埠及允許連線的掃描器 IP。";
        UpdateHint();
    }

    private void UpdateHint()
    {
        _linked.Visible = Serial && _mes.Checked && !Both;
        _autoOpen.Visible = _mes.Checked && _mode.SelectedIndex == 1;
        _mode.Visible = _modeTitle.Visible = _page.Visible = _mes.Checked;
        _mqttInfo.Visible = _keepOthers.Visible = MqttOnly;
        if (MqttOnly) _keepOthers.BringToFront(); else _mode.BringToFront();
        _addressTitle.Text = MqttOnly ? "MQTT 收集器狀態" : _mes.Checked ? "NAS 過站網頁網址" : "";
        _save.Text = MqttOnly && _original.Edge?.MqttEnabled != true ? "儲存並設定 MQTT" : "儲存設定";
        _save.Enabled = (_mes.Checked || _soda.Checked) && (!_soda.Checked || !IsUsb || _endpoint != null);
        if (!_mes.Checked && !_soda.Checked) { _hint.Text = "請至少勾選一個傳送目的地。"; return; }
        if (Both)
        {
            _hint.ForeColor = _mode.SelectedIndex == 1 || _original.Edge?.TestMode == false ? Color.Firebrick : Color.Teal;
            _hint.Text = _original.Edge is { MqttEnabled: true } current
                ? $"{(current.IsManaged ? "SODA" : "MQTT")} {(current.TestMode ? "測試" : "正式")}環境會收到原始掃碼。" +
                    (_mode.SelectedIndex == 1 ? "主程式輸入工號後自動帶入 MES。" : "MES 只預覽，不過站。")
                : "請先到「進階與工具 → MQTT 連線與舊版同步」設定 SODA 註冊或 MQTT 連線。";
            return;
        }
        if (MqttOnly)
        {
            _mqttInfo.Text = _original.Edge is { MqttEnabled: true } edge ?
                (edge.TestMode ? "測試環境" : "正式環境") + "　·　" + (edge.IsManaged ? "SODA 已註冊" : "已手動設定 MQTT") :
                "待設定。下一步可使用 SODA 註冊碼或手動設定 MQTT 連線。";
            _hint.ForeColor = Color.Teal;
            _hint.Text = _original.Edge?.IsManaged == true
                ? "線別與站點請在 SODA 綁定。上掃／下掃僅代表位置，扣料前須由後端核對頭站面別。"
                : "只收集原始掃碼。輸入工號後開始收集，工號隨每筆 MQTT 掃碼傳送。";
            return;
        }
        _hint.ForeColor = _mode.SelectedIndex == 1 ? Color.Firebrick : Color.Teal;
        _hint.Text = _mode.SelectedIndex == 1 ? "主程式輸入工號後開啟網頁，首次選線別與站點。正式掃碼會寫入 MES。" :
            "主畫面與網頁只預覽條碼，不寫入 MES 或傳送到 SODA。";
    }

    private void BuildGrid()
    {
        _grid.Rows.Clear();
        _grid.Columns.Clear();
        void Column(DataGridViewColumn col, string name, string title, int weight)
        {
            col.Name = name; col.HeaderText = title; col.FillWeight = weight;
            col.SortMode = DataGridViewColumnSortMode.NotSortable;
            _grid.Columns.Add(col);
        }
        Column(new DataGridViewCheckBoxColumn(), "enabled", "啟用", 68);
        if (!Serial) Column(new DataGridViewComboBoxColumn { Items = { "主動連線", "監聽" } }, "connection", "TCP 模式", 132);
        Column(new DataGridViewTextBoxColumn(), "address", Serial ? "COM 埠" : "IP 位址", 181);
        Column(new DataGridViewTextBoxColumn(), "rate", Serial ? "鮑率" : "連接埠", 96);
        if (!Serial) Column(new DataGridViewTextBoxColumn(), "peer", "掃描器 IP", 181);
        Column(new DataGridViewComboBoxColumn { Items = { "一般", "上掃", "下掃" } }, "role", "方向", 96);
        Column(new DataGridViewComboBoxColumn { Items = { "LF", "CR", "CRLF", "IDLE" } }, "framing", "結尾", 103);
        if (Serial)
        {
            Column(new DataGridViewTextBoxColumn { ReadOnly = true }, "presence", "Windows 偵測", 130);
            _ports = System.IO.Ports.SerialPort.GetPortNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        var rows = Serial ? _choices.Com : _choices.Network;
        foreach (var r in rows) AddRow(r);
        if (Serial)
        {
            foreach (var port in _ports.Order())
                if (!rows.Any(r => string.Equals(r.Address, port, StringComparison.OrdinalIgnoreCase)))
                    AddRow(new(false, port, "manual", "115200", "lf"));
        }
        if (_grid.Rows.Count == 0) AddRow(new(true, "", "manual", Serial ? "115200" : "55256", "lf"));
    }

    private void AddRow(StationRow r)
    {
        var values = Serial ? new object[] { r.Enabled, r.Address, r.Rate, LabelFor(r.Role), r.Framing.ToUpperInvariant() } :
            new object[] { r.Enabled, r.Listen ? "監聽" : "主動連線", r.Address, r.Rate, r.Peer, LabelFor(r.Role), r.Framing.ToUpperInvariant() };
        var row = _grid.Rows[_grid.Rows.Add(values)];
        if (Serial) ShowComState(row); else ShowPeer(row);
    }

    private void ShowComState(DataGridViewRow row)
    {
        var status = row.Cells["presence"];
        bool present = _ports.Contains(row.Cells["address"].Value?.ToString()?.Trim() ?? "");
        bool enabled = row.Cells["enabled"].Value is true;
        status.Value = present ? enabled ? "已偵測" : "未啟用" : "找不到埠";
        status.Style.ForeColor = !present && enabled ? Color.Firebrick : enabled ? Color.Teal : Color.DimGray;
    }

    private static void ShowPeer(DataGridViewRow row)
    {
        var peer = row.Cells["peer"];
        peer.ReadOnly = row.Cells["connection"].Value?.ToString() != "監聽";
        peer.Style.BackColor = peer.ReadOnly ? SystemColors.Control : SystemColors.Window;
    }

    private void ReadRows()
    {
        _grid.EndEdit();
        var rows = new List<StationRow>();
        foreach (DataGridViewRow r in _grid.Rows)
        {
            string Read(string key) => r.Cells[key].Value?.ToString()?.Trim() ?? "";
            rows.Add(new(r.Cells["enabled"].Value is true, Read("address"), Role(Read("role")),
                Read("rate"), Read("framing").ToLowerInvariant(), !Serial && Read("connection") == "監聽", Serial ? "" : Read("peer")));
        }
        if (Serial) _choices.Com = rows;
        else _choices.Network = rows;
    }

    private void ImportIni()
    {
        using var file = new OpenFileDialog { Filter = "SMT INI (*.ini)|*.ini", CheckFileExists = true };
        var defaults = Path.Combine(AppContext.BaseDirectory, "defaults", "SMT_Com_Server.ini");
        if (File.Exists(defaults)) file.FileName = defaults;
        if (file.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var imported = SmtIniImporter.Read(file.FileName).Configuration;
            _choices.Com = imported.ScannerProfiles.Select(StationRow.From).ToList();
            _choices.DedupMs = imported.DedupWindowMs;
            _mode.SelectedIndex = 0;
            BuildGrid();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "無法載入設備"); }
    }

    private void ConfigureLinked()
    {
        try
        {
            var answer = MessageBox.Show(this, "是否將勾選的 COM 清單及模式套用到主程式？\n\n「是」取代主程式的 COM 清單和去重時間，保留其他設備。\n「否」停用主程式的過站網頁。\n「取消」保留原設定。",
                "主程式連動設定", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button3);
            if (answer == DialogResult.Cancel) return;
            if (answer == DialogResult.No) Result = Prepare(_original, 0, "", null);
            else
            {
                ReadRows();
                _choices.Url = _page.Text.Trim();
                var inputs = new StationInputs(_choices, _mode.SelectedIndex == 1);
                var profiles = inputs.Config.ScannerProfiles;
                foreach (var p in profiles)
                {
                    var existing = _original.ScannerProfiles.FirstOrDefault(old => old.Transport == "serial" &&
                        old.Host.Equals(p.Host, StringComparison.OrdinalIgnoreCase));
                    if (existing != null) p.DeviceId = existing.DeviceId;
                }
                profiles.AddRange(UnifiedDeviceModel.Read(_original).Where(p => p.Transport != "serial" &&
                    (p.Transport == "hid" || _original.ScannerProfiles.Count != 0 ||
                     _original.Edge?.Devices.Any(d => d.DeviceId == p.DeviceId) == true)));
                var draft = Prepare(_original, _mode.SelectedIndex + 1, _choices.Url, inputs.Config);
                if (MessageBox.Show(this, (_mode.SelectedIndex == 1 ? "主程式將套用正式模式。網頁確認後會寫入 MES。" :
                    "主程式將套用測試模式，停用 HTTP 背景同步。") + "\n" + draft.SmtStationPage,
                    "確認主程式連動", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                Result = draft;
            }
            _choices.Destination = "linked";
            _choices.MqttTestMode = null;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "無法套用主程式設定"); }
    }

    internal static CollectorOptions Prepare(CollectorOptions original, int mode, string url, Settings? import)
    {
        var draft = UnifiedDeviceModel.Clone(original);
        draft.SmtStationPage = "";
        if (mode == 0) return draft;
        if (mode is not (1 or 2)) throw new ArgumentException("請選擇過站模式。");
        if (import != null)
        {
            draft = UnifiedDeviceModel.Apply(draft, import.ScannerProfiles);
            draft.DedupWindowMs = import.DedupWindowMs;
        }
        if (!draft.ScannerProfiles.Any(p => p.Transport == "serial") &&
            !(mode == 1 && draft.Edge?.Devices.Any(d => d.Kind == "hid" && d.Endpoint.StartsWith(@"\\?\HID#", StringComparison.OrdinalIgnoreCase)) == true))
            throw new ArgumentException("主程式正式過站需要 COM 掃描器。使用 USB 時，請將掃描來源改為 USB。");
        var target = mode == 2 ? CollectorEnvironmentMode.Production : CollectorEnvironmentMode.Test;
        if (CollectorEnvironment.RequiresEnrollment(draft, target) || CollectorEnvironment.RequiresMqttSetup(draft, target))
            throw new ArgumentException("此設備已有 MQTT 設定，請先至「進階與工具 → 收集參數與模式」切換環境，以保留正確的設備身分。");
        draft = CollectorEnvironment.CreateDraft(draft, target);
        draft.SmtStationPage = SmtStationServer.ValidatePage(url.Trim()).AbsoluteUri;
        draft.Validate();
        return draft;
    }

    private void SaveDraft()
    {
        try
        {
            if (!IsUsb) ReadRows();
            _choices.UsbRole = Role(_usbRole.Text);
            _choices.KeepOthers = _keepOthers.Checked;
            _choices.AutoOpen = _autoOpen.Checked;
            _choices.AutoCollect = true;
            _choices.Destination = MqttOnly ? "mqtt" : _mode.SelectedIndex == 1 ? "mes" : "preview";
            if (Both && _original.Edge?.MqttEnabled != true)
                throw new InvalidOperationException("請先到「進階與工具 → MQTT 連線與舊版同步」完成 SODA 註冊或 MQTT 設定。");
            _choices.MqttTestMode = Both ? _original.Edge!.TestMode : null;
            ScannerProfile? selected = null;
            if (IsUsb && _endpoint != null)
            {
                if (!RawKeyboardWindow.ListKeyboards().Contains(_endpoint, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException("掃描器已拔除。請重新偵測或掃碼確認。");
                _choices.UsbEndpoint = _endpoint;
                _choices.UsbFraming = _framing;
                selected = CollectorBinding.Usb(_original, _endpoint, _choices.UsbRole, _framing, ScannerIds);
            }
            if (IsUsb && _endpoint == null) _choices.UsbEndpoint = "";
            if (MqttOnly)
            {
                var rows = IsUsb ? new List<ScannerProfile> { selected ?? throw new InvalidOperationException("請先選擇實體掃描器。") } :
                    new StationInputs(_choices, false, forMqtt: true).Config.ScannerProfiles;
                var ids = new Dictionary<string, string>(ScannerIds);
                var draft = CollectorBinding.ForMqtt(_original, rows, _keepOthers.Checked, ids);
                var active = UnifiedDeviceModel.Read(draft);
                var inactive = UnifiedDeviceModel.Read(_original).Where(old =>
                    !active.Any(p => CollectorBinding.SameEndpoint(old, p))).Select(p => p.DeviceId).ToList();
                string details = "本次 MQTT 收集設備\n" + string.Join("\n", active.Select(p =>
                    $"{p.DeviceId}　{(p.Transport == "hid" ? "USB" : p.Host)}　{LabelFor(p.Role)}"));
                if (inactive.Count > 0) details += "\n\n以下設備將移出主程式收集清單\n" + string.Join("、", inactive);
                if (draft.Edge?.IsManaged == true)
                    details += "\n\n請在 SODA 核對設備代號、線別、站點及 MES Machine ID。此模式不開啟 MES 網頁。";
                details += "\n\n將停用舊版 HTTP 同步與 COM 網頁連動，保留歷史資料。已設定 MQTT 時，儲存後和下次開啟須先輸入工號，工號隨掃碼傳送。";
                if (MessageBox.Show(this, details, "確認套用 MQTT 收集清單", MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                _choices.ScannerIds = ids;
                Result = draft;
                DialogResult = DialogResult.OK;
                return;
            }
            _choices.Url = SmtStationServer.ValidatePage(_page.Text.Trim()).AbsoluteUri;
            bool production = _mode.SelectedIndex == 1;
            var inputs = IsUsb ? null : new StationInputs(_choices, production);
            string readers = Serial ? string.Join("、", inputs!.Config.ScannerProfiles.Select(p =>
                $"{p.Host} ({p.BaudRate} {p.Framing.ToUpperInvariant()})")) : _shown;
            if ((production || Both) && MessageBox.Show(this,
                $"啟動 {readers}，請確認已停用其他過站程式。\n" + _choices.Url +
                (!production || _choices.AutoOpen ? (production || Both ? "\n下次開啟程式輸入工號後，自動收集並開啟此網頁。" : "\n下次開啟程式會自動開啟預覽網頁。") : "") +
                (Both ? $"\nMQTT {(_choices.MqttTestMode == true ? "測試" : "正式")}環境將收到掃碼與工號，包含網頁預覽、暫停或未連線期間。" : "") +
                (production ? "\n輸入工號按 Enter 後，前景掃碼會寫入 MES，並可能累計治具次數。" : "\nMES 僅預覽，不寫入過站紀錄。"),
                "確認傳送目的地", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            if (IsUsb)
            {
                Usb = new UsbStation(_choices.Url, selected?.DeviceId ?? "手動預覽", _endpoint, _framing,
                    production, _choices.UsbRole);
            }
            Inputs = inputs;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "無法套用過站設定"); }
    }
}
