using System.Drawing;
using System.Windows.Forms;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private string[] _activeDeviceIds = Array.Empty<string>();

    private void RefreshDiscoveryAvailability()
    {
        var button = Controls.Find("DiscoverTcp", true).FirstOrDefault();
        if (button != null) button.Enabled = _collectorCts == null && _simulatorCts == null && !_stopping
            && _scannerProfiles.Count == 0 && _mode.SelectedItem?.ToString() == "connect";
    }

    internal static string RoleLabel(string role) => role switch
    {
        "top" => "上掃", "bottom" => "下掃", "manual" => "一般", _ => "未指定"
    };

    internal static string EndpointLabel(ScannerProfile device) => device.Transport switch
    {
        "hid" => "USB HID",
        "serial" => device.Host,
        "tcp-listen" => $"監聽 {device.Host}:{device.Port}",
        _ => $"{device.Host}:{device.Port}"
    };

    internal static string StateLabel(string state) => state switch
    {
        "connected" => "已連線", "listening" => "等待連入", "connecting" => "連線中",
        "detected" => "HID 已偵測", "retrying" => "等待重連", "starting" => "啟動中",
        "inactive" => "歷史設備", "stopped" => "未啟動", _ => "狀態未知"
    };

    internal static (string Text, bool Healthy) SummarizeDeviceHealth(IReadOnlyList<string> states)
    {
        if (states.Count == 0) return ("設備狀態未知", false);
        int connected = states.Count(s => s == "connected");
        int detected = states.Count(s => s == "detected");
        string ratio = $"{connected + detected}/{states.Count}";
        if (connected == states.Count) return ($"設備連線 {ratio}", true);
        // Raw Input enumeration only proves presence, never successful scanning.
        if (connected + detected == states.Count) return ($"含 HID 偵測 {ratio}", false);
        if (states.Any(s => s == "retrying")) return ($"等待重連 {ratio}", false);
        return ($"等待設備 {ratio}", false);
    }

    private void RefreshDeviceHealth()
    {
        if (_store == null || _stopping) return;
        if (_activeEdgeConfig is { UsesEdge: true } cfg && cfg.Edge.Devices.Any(d => d.Kind == "hid"))
        {
            try
            {
                var paths = RawKeyboardWindow.ListKeyboards().ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var d in cfg.Edge.Devices.Where(d => d.Kind == "hid"))
                    _store.SetDeviceState(d.DeviceId, paths.Contains(d.Endpoint) ? "detected" : "retrying");
            }
            catch { foreach (var d in cfg.Edge.Devices.Where(d => d.Kind == "hid")) _store.SetDeviceState(d.DeviceId, "unknown"); }
        }
        var snapshots = _store.DeviceSnapshots().ToDictionary(x => x.DeviceId, x => x.State, StringComparer.Ordinal);
        var result = SummarizeDeviceHealth(_activeDeviceIds.Select(id => snapshots.GetValueOrDefault(id, "unknown")).ToArray());
        var issue = _activeDeviceIds.FirstOrDefault(id => snapshots.GetValueOrDefault(id) is not ("connected" or "detected"));
        bool hid = _activeDeviceIds.Any(id => snapshots.GetValueOrDefault(id) == "detected");
        SetStatus(result.Text, result.Healthy ? Success : issue == null ? MutedModern : Warning);
        _networkNote.ForeColor = issue == null ? MutedModern : Warning;
        _networkNote.Text = issue != null
            ? $"{StateLabel(snapshots.GetValueOrDefault(issue, "unknown"))} · {issue}　點上方查看設備"
            : hid ? "已偵測到 HID，請掃碼核對收碼時間" : "已連線，點上方查看各設備的收碼時間";
    }

    // Edits a draft only. No production writes, no scan upload, no automatic hardware commands.
    private ScannerProfile? GuideNewScanner(IWin32Window owner)
    {
        using var dialog = new Form { Text = "新增掃描設備 · 連線引導", Font = Font,
            StartPosition = FormStartPosition.CenterParent, Size = new Size(620, 520),
            MinimumSize = new Size(490, 430), AutoScaleMode = AutoScaleMode.Dpi };
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14),
            ColumnCount = 2, AutoScroll = true };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Add(string label, Control control)
        {
            int row = panel.RowCount++;
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            panel.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
            control.Dock = DockStyle.Fill;
            panel.Controls.Add(control, 1, row);
        }
        var transport = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        transport.Items.AddRange(new object[] { "TCP 主動連線", "TCP 等待設備連入", "Serial / COM" });
        var id = new TextBox { Text = "SCANNER-" + Guid.NewGuid().ToString("N")[..6] };
        var host = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Text = "127.0.0.1" };
        var port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 55256 };
        var peer = new TextBox();
        var framing = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        framing.Items.AddRange(new object[] { "lf", "crlf", "cr", "idle" }); framing.SelectedIndex = 0;
        var discover = new Button { Text = "搜尋 TCP 候選 / 取樣", AutoSize = true };
        var hint = new Label { AutoSize = false, Dock = DockStyle.Fill };
        Add("1. 連線方式", transport); Add("2. 設備 ID", id); Add("3. IP / COM", host);
        Add("TCP Port", port); Add("來源 IP（Listen）", peer); Add("資料分隔符", framing); Add("4. 偵測候選", discover);
        int helpRow = panel.RowCount++; panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        panel.Controls.Add(hint, 0, helpRow); panel.SetColumnSpan(hint, 2);
        void RefreshMode()
        {
            bool serial = transport.SelectedIndex == 2, listen = transport.SelectedIndex == 1;
            port.Enabled = !serial; peer.Enabled = listen; discover.Enabled = !listen;
            discover.Text = serial ? "重新偵測 COM Port" : "搜尋 TCP 候選 / 取樣";
            hint.Text = serial ? "COM Port 為候選；請確認設備通訊參數與實際收碼。進階 Baud/Parity 可在清單編輯。"
                : listen ? "輸入本機監聽 IP、獨立 Port 及預期來源 IP；等待掃描器連入後驗證實際讀碼。"
                : "TCP 搜尋只能辨識可連線端點，不代表已確認掃描器。可取樣尾碼，正式收集前仍需實際驗證。";
        }
        transport.SelectedIndexChanged += (_, _) => { host.Items.Clear(); host.Text = transport.SelectedIndex == 2 ? "" : "127.0.0.1"; RefreshMode(); };
        transport.SelectedIndex = 0;
        discover.Click += (_, _) =>
        {
            if (transport.SelectedIndex == 2)
            {
                try {
                    string old = host.Text;
                    var ports = System.IO.Ports.SerialPort.GetPortNames().OrderBy(x => x).ToArray();
                    host.Items.Clear(); host.Items.AddRange(ports);
                    host.Text = ports.Contains(old, StringComparer.OrdinalIgnoreCase) ? old : "";
                    if (ports.Length == 1) host.SelectedIndex = 0;
                    hint.Text = $"偵測到 {ports.Length} 個 COM 候選；請核對設備後選擇。";
                } catch (Exception ex) { hint.Text = "COM 偵測失敗：" + ex.Message; }
                return;
            }
            using var finder = new DiscoveryDialog(host.Text.Trim(), (int)port.Value);
            if (finder.ShowDialog(dialog) != DialogResult.OK || finder.SelectedCandidate is not { } candidate) return;
            host.Text = candidate.Ip; port.Value = candidate.Port;
            if (finder.SelectedFraming is { } format) framing.SelectedItem = format;
            hint.Text = "已套用候選端點；尚未確認實際設備身分，請使用測試環境驗證。";
        };
        ScannerProfile? result = null;
        var apply = new Button { Text = "加入設備草稿", Dock = DockStyle.Fill };
        var cancel = new Button { Text = "取消", Dock = DockStyle.Fill, DialogResult = DialogResult.Cancel };
        int last = panel.RowCount++; panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        panel.Controls.Add(cancel, 0, last); panel.Controls.Add(apply, 1, last);
        apply.Click += (_, _) =>
        {
            var draft = new ScannerProfile { DeviceId = id.Text.Trim(),
                Transport = transport.SelectedIndex == 2 ? "serial" : transport.SelectedIndex == 1 ? "tcp-listen" : "tcp-connect",
                Host = host.Text.Trim(), Port = (int)port.Value, ExpectedPeerIp = peer.Enabled ? peer.Text.Trim() : "",
                Framing = framing.SelectedItem?.ToString() ?? "lf" };
            try { ScannerProfile.ValidateAll(new[] { draft }, (int)_apiPort.Value); result = draft; dialog.DialogResult = DialogResult.OK; }
            catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "設定未完成"); }
        };
        dialog.CancelButton = cancel; dialog.Controls.Add(panel);
        return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
    }
}
