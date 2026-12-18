using System.Text.RegularExpressions;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed class OperatorEntryDialog : Form
{
    private readonly TextBox _id = new() { Dock = DockStyle.Fill, Name = "OperatorId",
        Font = new Font("Microsoft JhengHei UI", 17), PlaceholderText = "輸入當班工號", TabIndex = 0 };
    private const string Instructions = "請用鍵盤輸入工號，按 Enter 確認。請勿掃描產品條碼。";
    private readonly Label _hint = new() { Dock = DockStyle.Fill, ForeColor = Color.SlateGray, Text = Instructions };
    private readonly System.Windows.Forms.Timer _confirm = new() { Interval = 250 };
    internal string? OperatorId { get; private set; }

    internal OperatorEntryDialog(string route)
    {
        Text = "Data Collector · 當班工號";
        Font = new Font("Microsoft JhengHei UI", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        BackColor = Color.White;
        ClientSize = new Size(510, 252);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20,12,20,12),
            ColumnCount = 1, RowCount = 4 };
        foreach (int height in new[] { 48, 66, 58, 56 })
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        grid.Controls.Add(new Label { Text = route, ForeColor = Color.Teal, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, Font = new Font(Font, FontStyle.Bold) }, 0, 0);
        grid.Controls.Add(_id, 0, 1);
        grid.Controls.Add(_hint, 0, 2);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var ok = new Button { Text = "確認工號", Size = new Size(125,40), BackColor = Color.Teal, ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Size = new Size(90,40) };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        grid.Controls.Add(buttons, 0, 3);
        Controls.Add(grid);
        AcceptButton = ok;
        CancelButton = cancel;
        Shown += (_, _) => _id.Focus();
        _id.TextChanged += (_, _) =>
        {
            _confirm.Stop();
            _hint.ForeColor = Color.SlateGray;
            _hint.Text = Instructions;
        };
        Deactivate += (_, _) => _confirm.Stop();
        ok.Click += (_, _) =>
        {
            if (!Valid(_id.Text.Trim()))
            {
                _hint.ForeColor = Color.Firebrick;
                _hint.Text = "工號限 1 至 32 碼，英數開頭，可含 .、_、-。";
                _id.Focus();
                _id.SelectAll();
                return;
            }
            // A paired keyboard scanner's Enter can arrive just before its raw-input notification.
            _confirm.Start();
        };
        _confirm.Tick += (_, _) =>
        {
            _confirm.Stop();
            if (!Visible || !Valid(_id.Text.Trim())) return;
            OperatorId = _id.Text.Trim();
            DialogResult = DialogResult.OK;
        };
    }

    internal static bool Valid(string id) =>
        Regex.IsMatch(id, @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,31}\z");

    internal void RejectScan()
    {
        _confirm.Stop();
        _id.Clear();
        _hint.ForeColor = Color.Firebrick;
        _hint.Text = "偵測到掃描器輸入，請改用鍵盤輸入工號。";
        _id.Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _confirm.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed partial class MainForm
{
    private bool _enteringOperator;

    // Called after device ownership is checked and before starting any worker or opening the page.
    private bool RequestOperator(bool mes, bool? mqttTest, out string? id)
    {
        id = null;
        if (!mes && mqttTest == null) return true;
        _enteringOperator = true;
        try
        {
            string route = string.Join("　＋　", new[] { mes ? "MES 正式過站" : null,
                mqttTest.HasValue ? mqttTest.Value ? "MQTT 測試" : "MQTT 正式" : null }.OfType<string>());
            using var dialog = new OperatorEntryDialog(route);
            var scanners = RawKeyboardWindow.ListKeyboards().Where(LocalScannerDiscovery.IsBarcodeScanner)
                .Select(path => new EdgeScannerProfile { Kind = "hid", Endpoint = path }).ToArray();
            using var guard = scanners.Length == 0 ? null :
                new RawKeyboardWindow(scanners, (_, _) => dialog.RejectScan(), pairing: true);
            if (!Visible || WindowState == FormWindowState.Minimized) RestoreWindow();
            if (dialog.ShowDialog(this) == DialogResult.OK && dialog.OperatorId != null)
            {
                id = dialog.OperatorId;
                return true;
            }
            _collectorMutex?.Dispose();
            _collectorMutex = null;
            SetStatus("等待輸入工號", Warning);
            return false;
        }
        finally { _enteringOperator = false; }
    }
}
