using System.Text.Json;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed class UsbDiscoveryDialog : Form
{
    private readonly DataGridView _list = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, MultiSelect = false, RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = false };
    private readonly Button _refresh = new() { Text = "重新整理 / 比對", AutoSize = true };
    private readonly Button _baseline = new() { Text = "記錄拔除後基準", AutoSize = true };
    private readonly Button _apply = new() { Text = "綁定選取裝置", AutoSize = true, Enabled = false };
    private readonly Button _copy = new() { Text = "複製診斷", AutoSize = true };
    private IReadOnlyList<UsbDeviceCandidate> _current = Array.Empty<UsbDeviceCandidate>();
    private HashSet<string>? _baselineKeys;
    private bool _loading;
    private string _diagnostic = "";
    public UsbDeviceCandidate? Selected { get; private set; }

    internal UsbDiscoveryDialog(string mode)
    {
        Text = "USB / Serial 掃描器探索與診斷";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1080, 650); MinimumSize = new Size(800, 480);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, Padding = new Padding(14) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.Controls.Add(new Label { Dock = DockStyle.Fill, Text =
            "1. 拔除掃描槍，按「記錄拔除後基準」。  2. 插回掃描槍，等 Windows 完成辨識後按「重新整理 / 比對」。\r\n" +
            "新增裝置會標記 NEW。可直接切換綁定 HID Keyboard 或 COM，不需先猜測模式。其他 USB / HID 只供診斷，不會收碼。\r\n" +
            "請勿綁定一般鍵盤；若有多個新增介面，請核對裝置名稱及用記事本掃碼測試。" }, 0, 0);
        foreach (var name in new[] { "差異", "裝置名稱", "通訊介面", "VID / PID", "Windows 狀態", "裝置路徑 / COM" })
            _list.Columns.Add(name, name);
        _list.Columns[0].FillWeight = 45; _list.Columns[1].FillWeight = 120; _list.Columns[2].FillWeight = 100;
        _list.Columns[3].FillWeight = 85; _list.Columns[4].FillWeight = 85; _list.Columns[5].FillWeight = 190;
        _list.SelectionChanged += (_, _) => UpdateApply();
        root.Controls.Add(_list, 0, 1); root.Controls.Add(_status, 0, 2);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill };
        _refresh.Click += async (_, _) => await ReloadAsync(false);
        _baseline.Click += async (_, _) => await ReloadAsync(true);
        _copy.Click += (_, _) => { if (!string.IsNullOrEmpty(_diagnostic)) Clipboard.SetText(_diagnostic); };
        _apply.Click += (_, _) =>
        {
            if (_loading || _list.SelectedRows.Count != 1 || _list.SelectedRows[0].Tag is not UsbDeviceCandidate c || !c.CanBind) return;
            if (c.Mode == "hid" && MessageBox.Show(this, "確認這是掃描器而非一般鍵盤？\r\nHID 掃碼內容仍可能輸入前景程式。", "確認綁定", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Selected = c; DialogResult = DialogResult.OK; Close();
        };
        buttons.Controls.Add(_baseline); buttons.Controls.Add(_refresh); buttons.Controls.Add(_apply); buttons.Controls.Add(_copy);
        root.Controls.Add(buttons, 0, 3); Controls.Add(root);
        Shown += async (_, _) => await ReloadAsync(false);
    }

    private void UpdateApply() => _apply.Enabled = !_loading && _list.SelectedRows.Count == 1 &&
        _list.SelectedRows[0].Tag is UsbDeviceCandidate c && c.CanBind;

    private async Task ReloadAsync(bool recordBaseline)
    {
        if (_loading) return;
        _loading = true; _refresh.Enabled = _baseline.Enabled = _copy.Enabled = _apply.Enabled = false;
        _status.Text = "正在讀取 Windows Raw Input、PnP 裝置及 COM Port…";
        try
        {
            var snapshot = await Task.Run(UsbDeviceDiscovery.Collect);
            if (IsDisposed || Disposing) return;
            _current = snapshot.Devices;
            var now = _current.Select(c => c.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (recordBaseline && snapshot.Errors.Count == 0) _baselineKeys = now;
            var baseline = _baselineKeys;
            int added = baseline == null ? 0 : now.Count(k => !baseline.Contains(k));
            int removed = baseline == null ? 0 : baseline.Count(k => !now.Contains(k));
            _list.Rows.Clear();
            foreach (var c in _current.OrderByDescending(c => baseline != null && !baseline.Contains(c.Key)).ThenByDescending(c => c.CanBind).ThenBy(c => c.Name))
            {
                bool isNew = baseline != null && !baseline.Contains(c.Key);
                int row = _list.Rows.Add(isNew ? "NEW" : "", c.Name, c.Interface, c.VidPid, c.Status, c.Binding);
                _list.Rows[row].Tag = c;
                if (isNew) _list.Rows[row].DefaultCellStyle.BackColor = Color.FromArgb(222, 245, 228);
            }
            _list.ClearSelection();
            _status.Text = $"共 {_current.Count} 個介面；可綁定 {_current.Count(c => c.CanBind)} 個。"
                + (recordBaseline && snapshot.Errors.Count == 0 ? " 已記錄基準，現在可插回掃描器。" :
                    baseline == null ? " 尚未記錄基準。" : $" 新增 {added} / 消失 {removed}。" )
                + (baseline != null && added == 0 && !recordBaseline ? "\r\n未發現新增介面：請確認記事本能否收碼、USB 線材/接頭、裝置管理員或遠端桌面轉接。" : "")
                + (snapshot.Errors.Count > 0 ? "\r\n部分探索失敗，結果不完整：" + string.Join("；", snapshot.Errors) : "");
            _diagnostic = _status.Text + "\r\n" + string.Join("\r\n", _current.Select(c =>
                $"{(baseline != null && !baseline.Contains(c.Key) ? "NEW " : "")}{c.Name} | {c.Interface} | {c.VidPid} | {c.Status} | {c.Binding}"))
                + "\r\n消失介面：" + (baseline == null ? "" : string.Join(", ", baseline.Where(k => !now.Contains(k))));
        }
        catch (Exception ex) { if (!IsDisposed) _status.Text = "探索失敗：" + ex.Message; }
        finally
        {
            _loading = false;
            if (!IsDisposed && !Disposing) { _refresh.Enabled = _baseline.Enabled = _copy.Enabled = true; UpdateApply(); }
        }
    }
}

internal sealed partial class MainForm
{
    private void UpdateTransportFields()
    {
        string? mode = _mode.SelectedItem?.ToString();
        _host.Enabled = _port.Enabled = mode is "connect" or "listen";
        _hidPath.Enabled = _hidSuffix.Enabled = mode == "hid";
        _comPort.Enabled = _baudRate.Enabled = _dataBits.Enabled = _parity.Enabled = _stopBits.Enabled = mode == "serial";
        _framing.Enabled = mode != "hid";
    }

    private void EditAdditionalSources()
    {
        if (_collectorCts != null) { MessageBox.Show(this, "請先停止 Collector。"); return; }
        using var form = new Form { Text = "額外掃描器設定", Size = new Size(850, 580), StartPosition = FormStartPosition.CenterParent };
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, Padding = new Padding(12) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 65)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        root.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "額外設備使用 JSON 設定（每台唯一 DeviceId）。按「加入目前設備」複製目前表單，或編輯既有項目；不可與主設備重複。將主表單改成另一台設備後再儲存。" }, 0, 0);
        var options = new JsonSerializerOptions { WriteIndented = true, PropertyNameCaseInsensitive = true };
        var edit = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, Text = JsonSerializer.Serialize(_additionalSources, options) };
        root.Controls.Add(edit, 0, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill };
        var add = new Button { Text = "加入目前設備", AutoSize = true };
        add.Click += (_, _) =>
        {
            try
            {
                var list = JsonSerializer.Deserialize<List<ScannerSource>>(edit.Text, options) ?? new();
                var c = ReadForm().ToCore();
                list.Add(new ScannerSource { Mode = c.Mode, DeviceId = c.DeviceId, Host = c.Host, Port = c.Port,
                    Framing = c.Framing, IdleGapMs = c.IdleGapMs, HidPath = c.HidPath, HidSuffix = c.HidSuffix,
                    ComPort = c.ComPort, BaudRate = c.BaudRate, DataBits = c.DataBits, Parity = c.Parity, StopBits = c.StopBits });
                edit.Text = JsonSerializer.Serialize(list, options);
            }
            catch (Exception ex) { MessageBox.Show(form, ex.Message); }
        };
        var save = new Button { Text = "套用至表單", AutoSize = true };
        save.Click += (_, _) =>
        {
            try
            {
                var list = JsonSerializer.Deserialize<List<ScannerSource>>(edit.Text, options) ?? throw new ArgumentException("Expected JSON array");
                if (list.Any(s => s == null)) throw new ArgumentException("Null source");
                _additionalSources = list;
                form.DialogResult = DialogResult.OK; form.Close();
            }
            catch (Exception ex) { MessageBox.Show(form, ex.Message); }
        };
        buttons.Controls.Add(add); buttons.Controls.Add(save); root.Controls.Add(buttons, 0, 2);
        form.Controls.Add(root); form.ShowDialog(this);
    }
}
