using System.Drawing;
using System.Windows.Forms;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private void ShowDeviceMonitor()
    {
        using var dialog = new Form { Text = "設備即時狀態與統計", Size = new Size(1000, 460), MinimumSize = new Size(650, 320),
            StartPosition = FormStartPosition.CenterParent, Font = Font };
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, RowHeadersVisible = false,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells, BackgroundColor = Color.White,
            AlternatingRowsDefaultCellStyle = { BackColor = Color.FromArgb(237, 242, 243) }
        };
        foreach (var (heading, width) in new[] { ("設備代號", 130), ("角色", 68), ("端點", 138), ("狀態", 104),
            ("最後收碼（本機時間）", 170), ("總筆數", 86), ("有效", 76), ("重複", 76), ("NOREAD", 90),
            ("本次串口接收", 260) })
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = heading, Width = LogicalToDeviceUnits(width),
                SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns[0].Frozen = true;
        grid.Columns[9].DisplayIndex = 4;
        var configured = DisplayDevices();
        grid.Columns[9].Visible = configured.Any(p => p.Transport == "serial");
        var rows = new Dictionary<string, DataGridViewRow>(StringComparer.Ordinal);
        foreach (var device in configured)
        {
            string id = device.DeviceId.Trim();
            int index = grid.Rows.Add(id, RoleLabel(device.Role), EndpointLabel(device));
            rows[id] = grid.Rows[index];
        }
        var triggerOn = new Button { Text = "手動 Trigger ON", AutoSize = true };
        var triggerOff = new Button { Text = "手動 Trigger OFF", AutoSize = true };
        var hint = new Label { AutoSize = true, Padding = new Padding(4, 6, 0, 0), ForeColor = MutedModern };
        void UpdateSelection()
        {
            string? id = grid.CurrentRow?.Cells[0].Value?.ToString();
            triggerOn.Enabled = id != null && !_stopping && _store?.CanTrigger(id, true) == true;
            triggerOff.Enabled = id != null && !_stopping && _store?.CanTrigger(id, false) == true;
        }
        grid.SelectionChanged += (_, _) => UpdateSelection();
        void Refresh()
        {
            // Keep the current row and both scroll offsets while live statistics change.
            try
            {
                var snapshots = _store?.DeviceSnapshots().ToDictionary(v => v.DeviceId, StringComparer.Ordinal);
                foreach (var (id, row) in rows)
                {
                    var data = snapshots?.GetValueOrDefault(id);
                    string state = data?.State ?? (_store == null ? "stopped" : "unknown");
                    row.Cells[3].Value = StateLabel(state);
                    row.Cells[3].Style.ForeColor = state switch
                    {
                        "connected" => Success, "retrying" => Warning, _ => InkModern
                    };
                    row.Cells[4].Value = DateTimeOffset.TryParse(data?.LastScanUtc, out var last)
                        ? last.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "—";
                    row.Cells[5].Value = data?.Total.ToString("N0") ?? "—";
                    row.Cells[6].Value = data?.Accepted.ToString("N0") ?? "—";
                    row.Cells[7].Value = data?.Duplicates.ToString("N0") ?? "—";
                    row.Cells[8].Value = data?.NoReads.ToString("N0") ?? "—";
                    var serial = _store?.SerialInput(id);
                    row.Cells[9].Value = serial == null ? "—" : $"{serial.Bytes} B  {serial.Issue}";
                }
                hint.Text = _store == null ? "收集中可查看收碼紀錄" : "僅列目前設定的設備，統計包含歷史收碼";
                UpdateSelection();
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                hint.Text = "統計讀取失敗，保留上次結果";
                triggerOn.Enabled = triggerOff.Enabled = false;
            }
        }
        using var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += (_, _) => Refresh();
        var commands = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 58, Padding = new Padding(8), AutoScroll = true, WrapContents = false };
        async Task Send(bool on)
        {
            string? id = grid.CurrentRow?.Cells[0].Value?.ToString();
            if (id == null || _store == null || _collectorCts == null) return;
            if (!_store.CanTrigger(id, on)) { MessageBox.Show(dialog, "此設備未連線或未設定對應 Trigger HEX。"); return; }
            timer.Stop();
            commands.Enabled = false;
            try
            {
                if (MessageBox.Show(dialog, $"向 {id} 發送已設定的 {(on ? "ON" : "OFF")} 指令？請確認設備已切換至可安全操作的測試狀態。", "確認手動觸發", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                await _store.TriggerAsync(id, on, _collectorCts.Token);
                AppendLog($"手動 Trigger {(on ? "ON" : "OFF")} 已送出至 {id}（不代表掃描成功）。");
            }
            catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "Trigger 未完成"); }
            finally
            {
                if (!dialog.IsDisposed && dialog.Visible)
                {
                    commands.Enabled = true;
                    timer.Start();
                }
            }
        }
        triggerOn.Click += async (_, _) => await Send(true);
        triggerOff.Click += async (_, _) => await Send(false);
        commands.Controls.AddRange(new Control[] { triggerOn, triggerOff, hint });
        dialog.Controls.Add(grid); dialog.Controls.Add(commands);
        var edge = _collectorCts != null ? _activeEdgeConfig?.Edge : _edge;
        if (edge?.IsManaged == true)
        {
            var binding = new TextBox { Dock = DockStyle.Top, ReadOnly = true, BorderStyle = BorderStyle.FixedSingle,
                AccessibleName = "SODA 設備綁定識別", TabStop = true };
            var copy = new Button { Text = "複製 SODA 綁定資料", AutoSize = true };
            string? installation = null;
            try { installation = ManagedIdentity.ReadExisting(); }
            catch (Exception error) { binding.Text = "無法取得安裝 UUID。請核對 SODA 安裝身分。"; AppendLog(error.Message); }
            void DisplayBinding()
            {
                string? device = grid.CurrentRow?.Cells[0].Value?.ToString();
                copy.Enabled = installation != null && device != null;
                if (installation != null)
                    binding.Text = device == null ? "請選擇掃描器" :
                        $"環境 {(edge.TestMode ? "test" : "production")}   設備 {device}   安裝 UUID {installation}";
            }
            copy.Click += (_, _) =>
            {
                try { Clipboard.SetText(binding.Text); }
                catch (System.Runtime.InteropServices.ExternalException) { MessageBox.Show(dialog, "無法複製，請稍後重試。"); }
            };
            grid.SelectionChanged += (_, _) => DisplayBinding();
            dialog.Shown += (_, _) => DisplayBinding();
            commands.Controls.Add(copy);
            commands.Controls.SetChildIndex(copy, 0);
            dialog.Controls.Add(binding);
        }
        Refresh(); timer.Start(); dialog.ShowDialog(this); timer.Stop();
    }

    private Task StartMultiSimulatorAsync()
    {
        // Prevent simulator mode from starting a collector against real devices.
        if (_scannerProfiles.Any(s => s.Transport != "tcp-connect" || s.Host != "127.0.0.1" || s.Framing == "idle")
            || !Path.GetFileName(_dbPath.Text).StartsWith("simulation-", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "請先按準備離線測試並選擇上下雙掃。模擬僅允許本機 TCP 與獨立 simulation SQLite。");
            return Task.CompletedTask;
        }
        if (_syncEnabled.Checked && MessageBox.Show(this, "模擬資料將上傳，請確認是隔離測試環境。繼續？", "模擬上傳", MessageBoxButtons.YesNo) != DialogResult.Yes)
            return Task.CompletedTask;
        var cts = new CancellationTokenSource();
        _simulatorCts = cts;
        _simulatorTask = RunMultiAsync(cts);
        AppendLog($"已啟動 {_scannerProfiles.Count} 台本機模擬掃描器（每 5 筆重複、每 10 筆 NOREAD）。");
        UpdateButtons();
        _ = WatchSimulatorAsync(_simulatorTask);
        return Task.CompletedTask;
    }

    private async Task RunMultiAsync(CancellationTokenSource cts)
    {
        var tasks = _scannerProfiles.Select(s => SimulatorRunner.RunAsync(new[] {
            "--mode", "server", "--host", "127.0.0.1", "--port", s.Port.ToString(),
            "--interval-ms", "500", "--repeat-every", "5", "--no-read-every", "10", "--delimiter", s.Framing
        }, cts.Token)).ToArray();
        try { await await Task.WhenAny(tasks); }
        finally { cts.Cancel(); try { await Task.WhenAll(tasks); } catch (OperationCanceledException) when (cts.IsCancellationRequested) { } }
    }
}
