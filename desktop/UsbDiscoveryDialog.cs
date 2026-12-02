using System.IO.Ports;
using System.Text.Json;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed class UsbDiscoveryDialog : Form
{
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, HorizontalScrollbar = true };
    private readonly string _mode;
    private sealed record Candidate(string Path)
    {
        public override string ToString() => Path;
    }
    public string? Selected { get; private set; }

    internal UsbDiscoveryDialog(string mode)
    {
        _mode = mode; Text = mode == "hid" ? "USB HID 鍵盤裝置探索" : "Serial / COM 裝置探索";
        StartPosition = FormStartPosition.CenterParent; Size = new Size(900, 420);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, Padding = new Padding(14) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.Controls.Add(new Label { Dock = DockStyle.Fill, Text = mode == "hid"
            ? "此清單包含一般鍵盤。拔除掃描器後重新整理，再插回並重新整理，選擇新出現的裝置路徑。請勿綁定一般鍵盤。"
            : "拔插 USB Virtual COM 掃描器後重新整理，確認新增的 COM Port。RS-232 需核對實體接線。" }, 0, 0);
        root.Controls.Add(_list, 0, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill };
        var refresh = new Button { Text = "重新整理", AutoSize = true };
        refresh.Click += (_, _) => Reload();
        var apply = new Button { Text = "綁定選取裝置", AutoSize = true };
        apply.Click += (_, _) =>
        {
            if (_list.SelectedItem is not Candidate c) return;
            if (_mode == "hid" && MessageBox.Show(this, "確認這是掃描器而非一般鍵盤？", "確認綁定", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Selected = c.Path; DialogResult = DialogResult.OK; Close();
        };
        buttons.Controls.Add(refresh); buttons.Controls.Add(apply);
        root.Controls.Add(buttons, 0, 2); Controls.Add(root); Shown += (_, _) => Reload();
    }
    private void Reload()
    {
        try
        {
            _list.Items.Clear();
            IEnumerable<string> values = _mode == "hid" ? RawKeyboard.Devices().Values : SerialPort.GetPortNames();
            foreach (var path in values.Distinct(StringComparer.OrdinalIgnoreCase).Order())
                _list.Items.Add(new Candidate(path));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "探索失敗"); }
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
