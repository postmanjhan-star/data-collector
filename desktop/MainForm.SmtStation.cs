using System.Diagnostics;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private string _stationPage = "";
    private SmtStationServer? _stationServer;
    private bool _stationActive;
    private StationSessionDialog? _sessionWindow;

    private bool ResumeStation()
    {
        if (!StationChoices.HasSaved) return false;
        try
        {
            var original = ReadForm();
            var saved = StationChoices.Load(original, false, true);
            if (!saved.ResumeMes) return false;
            using var guard = new Mutex(false, "HF811Collector-Collector", out bool first);
            if (!first || !CanMaintainData) throw new InvalidOperationException("已有收集器運作，無法自動開啟過站。");
            if (saved.Source == "USB")
                RunStation(saved.RestoreUsb(original, RawKeyboardWindow.ListKeyboards()), null, saved.MqttTestMode);
            else
                RunStation(null, new StationInputs(saved, true), saved.MqttTestMode);
        }
        catch (Exception error) { ReportError("未啟動 MES，請檢查「掃描與傳送設定」", error); }
        // A failed MES restart must never route the scanner to the background collector.
        return true;
    }

    private void RunStation(UsbStation? usb, StationInputs? inputs, bool? mqttTestMode, Action? remember = null)
    {
        var mqtt = mqttTestMode.HasValue ? CollectorBinding.ForStation(ReadForm(), usb, inputs, mqttTestMode.Value) : null;
        var source = inputs?.Source.ToLowerInvariant() ?? "usb";
        int dedup = inputs?.Config.DedupWindowMs ?? 1500;
        using var store = mqtt != null ? new ScanStore(mqtt.DatabasePath, dedup, mqtt.NoReadValue)
            : (inputs?.Production ?? usb!.Production)
            ? new ScanStore(Path.Combine(Path.GetDirectoryName(ConfigFile.PathName)!, "data",
                $"smt-{source}.sqlite3"), dedup, "NOREAD")
            : inputs == null ? null : ScanStore.Preview(dedup);
        using var session = new StationSessionDialog(usb, store, true, inputs, mqtt);
        remember?.Invoke();
        _stationActive = true;
        _sessionWindow = session;
        // Do not show an idle SODA dashboard behind an active MES workstation.
        Hide();
        try { session.ShowDialog(this); }
        finally
        {
            _sessionWindow = null;
            _stationActive = false;
            if (!_closingForReal) RestoreWindow();
        }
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

    private void ConfigureStation()
    {
        if (!CanConfigureEdge)
        {
            MessageBox.Show(this, "請先停止收集與模擬，再變更掃描與傳送設定。", "SMT 中間站");
            return;
        }
        using var guard = new Mutex(false, "HF811Collector-Collector", out bool first);
        if (!first) { MessageBox.Show(this, "請先關閉獨立 USB 測試視窗或停止另一個 Collector。"); return; }
        try
        {
            using var dialog = new SmtStationDialog(ReadForm());
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (dialog.Inputs != null || dialog.Usb != null)
            {
                RunStation(dialog.Usb, dialog.Inputs, dialog.MqttTestMode, dialog.Remember);
                return;
            }
            if (dialog.Result is { } draft && CommitDeviceDraft(draft))
            {
                dialog.Remember();
                if (dialog.MqttOnly)
                {
                    SwitchPage(3);
                    AppendLog("已套用收集器清單。請確認 MQTT 連線設定，再啟動收集。");
                    return;
                }
                AppendLog(string.IsNullOrEmpty(draft.SmtStationPage) ? "已停用 SMT 中間站。" :
                    "已儲存 SMT 中間站設定。啟動收集後，請選「設定 → 開啟 SMT 過站網頁」。");
            }
        }
        catch (Exception error) { ReportError("無法套用掃描與傳送設定", error); }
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
    private readonly CheckBox _autoOpen = new() { Name = "AutoOpenMes", AutoSize = true, Text = "下次啟動自動開啟 MES 網頁" };
    private readonly Label _modeTitle = new() { Text = "MES 過站模式", AutoSize = true, Margin = new Padding(0, 4, 12, 0) };
    private readonly Label _addressTitle = new();
    private readonly Label _mqttInfo = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly Button _linked = new() { Text = "舊版 COM 連動…", AutoSize = true, Name = "StationLink" };
    internal bool MqttOnly => _soda.Checked && !_mes.Checked;
    private bool Both => _soda.Checked && _mes.Checked;
    internal bool? MqttTestMode => _choices.MqttTestMode;
    private readonly ComboBox _source = Drop("StationSource", "USB", "COM", "Network");
    private const string LiveMode = "MES 正式過站 · 輸入工號後生效";
    private readonly ComboBox _mode = Drop("StationMode", "MES 預覽 · 不過站", LiveMode);
    private readonly ComboBox _usbRole = Drop("UsbRole", "一般", "上掃", "下掃");
    private readonly TextBox _page = new() { Dock = DockStyle.Fill, PlaceholderText = "http://NAS/mes/SMT/html/smt_station_collector.html" };
    private readonly Label _hint = new() { Dock = DockStyle.Fill, ForeColor = Color.Teal };
    private readonly Label _summary = new() { Dock = DockStyle.Fill };
    private readonly Label _usb = new() { AutoSize = true, Margin = new Padding(0, 7, 10, 0) };
    private readonly Button _save = new() { Text = "啟動並開啟網頁", Size = new Size(202, 37) };
    private readonly Button _import = new() { Text = "載入 INI", AutoSize = true };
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
        if (_endpoint != null && (!useSaved || !StationChoices.HasSaved)) _choices.Source = "USB";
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
        _toolbar.Controls.AddRange(new Control[] { add, remove, _import });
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
        string id = CollectorBinding.Usb(_original, endpoint, _choices.UsbRole, _framing).DeviceId;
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
        _import.Visible = Serial;
        _root.RowStyles[3].Height = IsUsb ? 0 : 150;
        if (WindowState == FormWindowState.Normal) ClientSize = new Size(ClientSize.Width, IsUsb ? 462 : 612);

        if (!IsUsb) BuildGrid();
        _summary.Text = IsUsb ? (_endpoint == null ? "接上支援的掃描器後按「重新偵測」。多支時請按「掃碼確認 USB」。" : "已辨識，直接選擇用途即可。需要確認裝置或尾碼時，按「掃碼確認 USB」。") :
            Serial ? "只勾選要使用的 COM 埠。單支即可運作，方向可自由搭配。埠名、鮑率和結尾皆可修改。" :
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
        _save.Text = MqttOnly ? "套用並設定 MQTT" : Both ? "同步啟動並開啟網頁" : "啟動並開啟網頁";
        _save.Enabled = (_mes.Checked || _soda.Checked) && (!_soda.Checked || !IsUsb || _endpoint != null);
        if (!_mes.Checked && !_soda.Checked) { _hint.Text = "請至少勾選一個傳送目的地。"; return; }
        if (Both)
        {
            _hint.ForeColor = _mode.SelectedIndex == 1 || _original.Edge?.TestMode == false ? Color.Firebrick : Color.Teal;
            _hint.Text = _original.Edge is { MqttEnabled: true } current
                ? $"{(current.IsManaged ? "SODA" : "MQTT")} {(current.TestMode ? "測試" : "正式")}環境會收到原始掃碼。" +
                    (_mode.SelectedIndex == 1 ? "MES 輸入工號後正式過站。" : "MES 只預覽，不過站。")
                : "請先到「進階與工具 → MQTT 連線與舊版同步」設定 SODA 註冊或 MQTT 連線。";
            return;
        }
        if (MqttOnly)
        {
            _mqttInfo.Text = _original.Edge is { MqttEnabled: true } edge ?
                (edge.TestMode ? "測試環境" : "正式環境") + "　·　" + (edge.IsManaged ? "SODA 已註冊" : "已手動設定 MQTT") :
                "待設定。下一步可使用 SODA 註冊碼或手動設定 MQTT 連線。";
            _hint.ForeColor = Color.Teal;
            _hint.Text = "只收集原始掃碼，不呼叫過站 API。套用後請核對連線，再啟動收集。";
            return;
        }
        _hint.ForeColor = _mode.SelectedIndex == 1 ? Color.Firebrick : Color.Teal;
        _hint.Text = _mode.SelectedIndex == 1 ? "首次選線別與站點，輸入工號按 Enter 後掃碼會寫入 MES。不傳送到 SODA。" :
            "只在網頁查看條碼，不寫入 MES，也不傳送到 SODA。";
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
        var rows = Serial ? _choices.Com : _choices.Network;
        foreach (var r in rows) AddRow(r);
        if (Serial)
        {
            foreach (var port in System.IO.Ports.SerialPort.GetPortNames().Order())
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
        if (!Serial) ShowPeer(row);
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
                selected = CollectorBinding.Usb(_original, _endpoint, _choices.UsbRole, _framing);
            }
            if (MqttOnly)
            {
                var rows = IsUsb ? new List<ScannerProfile> { selected ?? throw new InvalidOperationException("請先選擇實體掃描器。") } :
                    new StationInputs(_choices, false, forMqtt: true).Config.ScannerProfiles;
                var draft = CollectorBinding.ForMqtt(_original, rows, _keepOthers.Checked);
                var active = UnifiedDeviceModel.Read(draft);
                var inactive = UnifiedDeviceModel.Read(_original).Where(old =>
                    !active.Any(p => CollectorBinding.SameEndpoint(old, p))).Select(p => p.DeviceId).ToList();
                string details = "本次 MQTT 收集設備\n" + string.Join("\n", active.Select(p =>
                    $"{p.DeviceId}　{(p.Transport == "hid" ? "USB" : p.Host)}　{LabelFor(p.Role)}"));
                if (inactive.Count > 0) details += "\n\n以下設備將移出主程式收集清單\n" + string.Join("、", inactive);
                details += "\n\n將停用舊版 HTTP 同步與 COM 網頁連動，保留歷史資料。套用後不會自動啟動。";
                if (MessageBox.Show(this, details, "確認套用 MQTT 收集清單", MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                Result = draft;
                DialogResult = DialogResult.OK;
                return;
            }
            _choices.Url = SmtStationServer.ValidatePage(_page.Text.Trim()).AbsoluteUri;
            bool production = _mode.SelectedIndex == 1;
            var inputs = IsUsb ? null : new StationInputs(_choices, production);
            if ((production || Both) && MessageBox.Show(this,
                $"啟動 {_shown} 掃描器，請確認已停用其他過站程式。\n" + _choices.Url +
                (production && _choices.AutoOpen ? "\n下次啟動將自動開啟此網頁。" : "") +
                (Both ? $"\nMQTT {(_choices.MqttTestMode == true ? "測試" : "正式")}環境將立即收碼，包含網頁預覽、暫停或未連線期間。" : "") +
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
