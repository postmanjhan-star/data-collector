using System.Drawing;
using System.Windows.Forms;
using HF811Collector;

namespace HF811Collector.Desktop;

/// <summary>
/// Zero-touch SODA Device Enrollment dialog (Data Collector 2.3.0 / SODA-EDGE-002).
/// Operator enters only SODA Server URL + one-time Enrollment Code; MQTT host/port/user/password/TLS
/// are automatically configured and persisted using environment-isolated Windows DPAPI.
/// </summary>
internal sealed class SodaEnrollmentDialog : Form
{
    readonly Settings _cfg;
    readonly TextBox _sodaUrl = new() { Dock = DockStyle.Fill, PlaceholderText = "https://192.168.16.16" };
    readonly TextBox _code = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true, PlaceholderText = "SODA-ENR-..." };
    readonly CheckBox _showCode = new() { Text = "顯示 Enrollment Code", AutoSize = true };
    readonly TextBox _caFile = new() { Dock = DockStyle.Fill, PlaceholderText = "選填：IT 核准之內部公開 Root CA 檔案 (.crt / .pem)" };
    readonly Label _status = new() { Dock = DockStyle.Fill, AutoSize = false, ForeColor = Color.FromArgb(40, 70, 100) };
    readonly Button _enrollBtn = new() { Text = "開始自動註冊並取得 MQTT 設定", Width = 230, Height = 34 };
    readonly Button _cancelBtn = new() { Text = "取消", Width = 90, Height = 34 };

    public EdgeOptions? EnrolledEdge { get; private set; }
    public SodaEnrollmentResult? Result { get; private set; }

    public SodaEnrollmentDialog(Settings cfg)
    {
        _cfg = cfg;
        Text = "SODA 設備自動註冊 (Enrollment Code)";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(640, 390);
        MinimumSize = new Size(580, 360);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;

        string installationId = ManagedIdentity.LoadOrCreate();
        _sodaUrl.Text = !string.IsNullOrWhiteSpace(cfg.Edge.SodaServerUrl) ? cfg.Edge.SodaServerUrl : "https://192.168.16.16";
        _caFile.Text = cfg.Edge.MqttCaFile ?? "";

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 8, Padding = new Padding(16) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        Controls.Add(root);

        void Row(int r, string label, Control ctrl)
        {
            root.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, r);
            root.Controls.Add(ctrl, 1, r);
        }

        Row(0, "本機 Installation UUID", new TextBox { Text = installationId, ReadOnly = true, Dock = DockStyle.Fill });
        Row(1, "Collector ID", new TextBox { Text = cfg.CollectorId, ReadOnly = true, Dock = DockStyle.Fill });
        Row(2, "SODA Server URL", _sodaUrl);
        Row(3, "Enrollment Code", _code);
        Row(4, "顯示輸入", _showCode);

        var caPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        caPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        caPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
        var browse = new Button { Text = "瀏覽...", Dock = DockStyle.Fill };
        browse.Click += (_, _) =>
        {
            using var ofd = new OpenFileDialog { Filter = "PEM / CRT 憑證|*.crt;*.pem;*.cer|所有檔案|*.*" };
            if (ofd.ShowDialog(this) == DialogResult.OK) _caFile.Text = ofd.FileName;
        };
        caPanel.Controls.Add(_caFile, 0, 0);
        caPanel.Controls.Add(browse, 1, 0);
        Row(5, "應用程式 CA (選填)", caPanel);

        _status.Text = "註冊完成後將自動套用 Broker、TLS 與環境隔離 DPAPI 密碼；絕不刪除既有 SQLite 待傳掃碼。";
        root.SetColumnSpan(_status, 2);
        root.Controls.Add(_status, 0, 6);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.Add(_cancelBtn);
        actions.Controls.Add(_enrollBtn);
        root.SetColumnSpan(actions, 2);
        root.Controls.Add(actions, 0, 7);

        _showCode.CheckedChanged += (_, _) => _code.UseSystemPasswordChar = !_showCode.Checked;
        _cancelBtn.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _enrollBtn.Click += async (_, _) => await RunEnrollAsync();
    }

    async Task RunEnrollAsync()
    {
        _enrollBtn.Enabled = false;
        _cancelBtn.Enabled = false;
        ControlBox = false;
        _status.ForeColor = Color.FromArgb(40, 70, 100);
        _status.Text = "正在透過受信任 HTTPS 向 SODA 驗證 Enrollment Code 並自動配置 EMQX...";
        try
        {
            string url = _sodaUrl.Text.Trim();
            string ca = _caFile.Text.Trim();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var enrolled = await SodaEnrollmentClient.EnrollAsync(
                url,
                _code.Text.Trim(),
                _cfg.CollectorId,
                customCaFile: string.IsNullOrWhiteSpace(ca) ? null : ca,
                token: cts.Token);

            var updatedEdge = SodaEnrollmentClient.ApplyEnrollment(_cfg.EdgeConfiguration ?? _cfg.Edge, url, enrolled, persistSecret: false);
            if (!string.IsNullOrWhiteSpace(ca)) updatedEdge.MqttCaFile = ca;
            EnrolledEdge = updatedEdge;
            Result = enrolled;
            _code.Clear();

            MessageBox.Show(
                this,
                $"SODA 設備自動註冊成功！\n\n" +
                $"環境：{enrolled.Environment}\n" +
                $"Broker：{enrolled.MqttHost}:{enrolled.MqttPort} (TLS={enrolled.MqttTls})\n" +
                $"MQTT Username：{enrolled.MqttUsername}\n" +
                 $"按確定後將嘗試儲存設定與 DPAPI 密碼；儲存失敗請重新簽發註冊碼。\n\n" +
                $"請點擊「啟動收集」並於 SODA 介面完成設備核准與站點綁定。",
                "SODA 設備註冊完成",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            _status.ForeColor = Color.FromArgb(178, 55, 55);
            _status.Text = "註冊失敗：" + ex.Message;
            MessageBox.Show(this, ex.Message, "SODA 設備註冊失敗", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            if (!IsDisposed) { _enrollBtn.Enabled = true; _cancelBtn.Enabled = true; ControlBox = true; }
        }
    }
}
