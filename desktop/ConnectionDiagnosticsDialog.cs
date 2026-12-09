using System.Drawing;
using System.Windows.Forms;
using HF811Collector;

namespace HF811Collector.Desktop;

/// <summary>
/// Step-by-step Connection Diagnostic Wizard displaying separate verdicts for
/// SODA HTTPS API, TCP/Firewall, TLS/CA/SAN, MQTT Auth, Topic ACL, Inventory/Heartbeat, and SODA ACK.
/// </summary>
internal sealed class ConnectionDiagnosticsDialog : Form
{
    readonly Settings _cfg;
    readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
    };
    readonly Button _runBtn = new() { Text = "重新診斷", Width = 110, Height = 32 };
    readonly Button _closeBtn = new() { Text = "關閉", Width = 90, Height = 32 };

    public ConnectionDiagnosticsDialog(Settings cfg)
    {
        _cfg = cfg;
        Text = "SODA / EMQX 連線診斷精靈";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(780, 440);
        MinimumSize = new Size(680, 380);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new Padding(12) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        Controls.Add(root);

        root.Controls.Add(new Label
        {
            Text = "逐階段驗證 SODA HTTPS、TCP/Firewall、TLS 憑證/SAN、MQTT 認證、Topic ACL 與 SODA 入庫 ACK：",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);

        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "檢查階段", FillWeight = 28 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "結果", FillWeight = 12 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "診斷詳情", FillWeight = 60 });
        root.Controls.Add(_grid, 0, 1);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.Add(_closeBtn);
        actions.Controls.Add(_runBtn);
        root.Controls.Add(actions, 0, 2);

        _closeBtn.Click += (_, _) => Close();
        _runBtn.Click += async (_, _) => await RunChecksAsync();
        Shown += async (_, _) => await RunChecksAsync();
    }

    async Task RunChecksAsync()
    {
        _runBtn.Enabled = false;
        _grid.Rows.Clear();
        _grid.Rows.Add("診斷中", "...", "正在逐階段檢查連線、TLS 憑證與 MQTT ACL...");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var items = await SodaDiagnostics.RunAsync(_cfg, cts.Token);
            if (IsDisposed) return;
            _grid.Rows.Clear();
            foreach (var item in items)
            {
                int idx = _grid.Rows.Add(item.Stage, item.Status, item.Detail);
                var cell = _grid.Rows[idx].Cells[1];
                cell.Style.ForeColor = item.Status switch
                {
                    "PASS" => Color.FromArgb(20, 130, 80),
                    "FAIL" => Color.FromArgb(180, 45, 45),
                    "WARN" => Color.FromArgb(180, 110, 20),
                    _ => Color.FromArgb(70, 95, 120),
                };
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _grid.Rows.Clear();
                _grid.Rows.Add("診斷異常", "FAIL", ex.Message);
            }
        }
        finally
        {
            if (!IsDisposed) _runBtn.Enabled = true;
        }
    }
}
