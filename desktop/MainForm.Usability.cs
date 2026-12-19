using System.Drawing;
using System.Windows.Forms;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private readonly Label _overviewSync = MLabel("尚未啟動", 12, true, MutedModern);
    private readonly Label _overviewSyncDetail = MLabel("啟動後顯示 SQLite 與伺服器回執", 9, false, MutedModern);

    private void RefreshTransportHint()
    {
        string url = _serverUrl.Text.Trim();
        if (!_applyingSyncSettings)
        {
            int scheme = url.StartsWith("mqtts://", StringComparison.OrdinalIgnoreCase) ? 1 : url.StartsWith("mqtt://", StringComparison.OrdinalIgnoreCase) ? 2 : url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 3 : url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 0 : -1;
            if (scheme >= 0 && _transportChoice.SelectedIndex != scheme)
            {
                _applyingSyncSettings = true;
                _transportChoice.SelectedIndex = scheme;
                _applyingSyncSettings = false;
            }
        }
        bool mqtt = url.StartsWith("mqtts://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("mqtt://", StringComparison.OrdinalIgnoreCase);
        _transportHint.Text = _edge is { MqttEnabled: true } edge
            ? $"目前設定：{(edge.TestMode ? "測試" : "正式")} · {(edge.IsManaged ? "SODA v3" : "舊版 Edge MQTT")} · {edge.MqttHost}:{edge.MqttPort}"
            : mqtt
            ? $"MQTT 帳號 = Collector ID；{_collectorId.Text.Trim()}；僅 smt/test/v1"
            : "HTTP：輸入完整 /scans/batch URL，跨機器使用 HTTPS";
        _serverKey.PlaceholderText = mqtt ? "留空保留原密碼（DPAPI）" : "留空保留原 API Key（DPAPI）";
    }

    private void TransportChoiceChanged()
    {
        if (_applyingSyncSettings) return;
        string[] prefixes = { "https://", "mqtts://", "mqtt://", "http://" };
        int i = _transportChoice.SelectedIndex;
        if (i < 0 || i >= prefixes.Length) return;
        if (!_serverUrl.Text.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase))
        {
            // Never silently carry an HTTP path or a broker host into a different transport.
            _serverUrl.Text = i == 2 ? "mqtt://127.0.0.1:1883" : i == 3 ? "http://127.0.0.1:18090/api/v1/collector/scans/batch" : prefixes[i];
        }
        RefreshTransportHint();
    }

    private void SetConfigurationEditable(bool editable)
    {
        foreach (Control c in new Control[] { _mode, _host, _device, _port, _framing, _reconnect, _dedup, _idleGap,
            _noRead, _apiPort, _dbPath, _syncEnabled, _collectorId, _serverUrl, _serverKey, _syncInterval, _batchSize,
            _transportChoice, _showSecret, _editScannerProfiles })
            c.Enabled = editable;
        if (_scannerProfiles.Count > 0)
            foreach (Control c in new Control[] { _mode, _host, _device, _port, _framing, _reconnect, _idleGap })
                c.Enabled = false;
        if (_edge is { MqttEnabled: true } || _edge is { TestMode: true })
            foreach (Control c in new Control[] { _syncEnabled, _serverUrl, _serverKey, _transportChoice, _showSecret, _syncInterval, _batchSize })
                c.Enabled = false;
        RefreshDiscoveryAvailability();
        if (_collectorCts == null) UpdateConnectionLine();
    }

    private void BrowseDatabase()
    {
        if (_collectorCts != null || _simulatorCts != null) return;
        using var dialog = new SaveFileDialog { Title = "選擇 SQLite 資料庫（不會刪除或覆寫現有資料）",
            Filter = "SQLite database (*.sqlite3)|*.sqlite3|All files (*.*)|*.*",
            DefaultExt = "sqlite3", OverwritePrompt = false, CheckPathExists = true, FileName = "scans.sqlite3" };
        if (dialog.ShowDialog(this) == DialogResult.OK) _dbPath.Text = dialog.FileName;
    }

    private void PrepareOfflineTest()
    {
        if (_edge?.TestMode != true)
        {
            MessageBox.Show(this, "請先在設定頁套用測試模式，再準備離線測試。", "測試模式");
            return;
        }
        if (!CanConfigureEdge)
        {
            MessageBox.Show(this, "先停止收集及模擬器，才能準備測試設定。");
            return;
        }
        if (MessageBox.Show(this, "將目前表單改為離線模擬設定，使用新的 SQLite 並停用背景上傳。原資料庫不變；請先備份原設定，確認後再按「繼續收集」。", "準備離線測試", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        bool dual = MessageBox.Show(this, "是否使用上下雙掃模擬？\n是：兩台本機 TCP 掃描器；否：原本單台模擬。", "模擬設備", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        try
        {
            var draft = CollectorEnvironment.CreateOfflineTestDraft(ReadForm(), dual);
            Apply(draft);
            _serverKey.Clear();
            ResetScanFeed();
            RefreshOperatorMode();
            UpdateButtons();
            SwitchPage(1);
            AppendLog("已準備獨立離線測試表單；請確認設定，再按「模擬掃描」和「繼續收集」。");
        }
        catch (Exception ex) { ReportError("無法準備離線測試", ex); }
    }

    internal static void RunLayoutSelfTest()
    {
        UnifiedDeviceDialog.SelfTest();
        CollectorEnvironment.SelfTest();
        RunScanViewSelfTest();
        CheckStationMainWindow();
        using var form = new MainForm(false, layoutTest: true);
        try
        {
            form.ShowInTaskbar = false;
            form.Show();
            form.Size = new Size(1100, 740);
            form.PerformLayout();
            Application.DoEvents();
            var menu = form._settingsMenuButton.ContextMenuStrip;
            if (menu is null || menu.Items.Find("UpdateCenterAction", true).Length != 1)
                throw new InvalidOperationException("Update center missing from settings menu");
            if (menu.Items.Find("ImportSmtIniAction", true).Length != 1)
                throw new InvalidOperationException("SMT INI import missing from settings menu");
            if (menu.Items.Find("SmtStationSettings", false).Length != 1 ||
                menu.Items[0].Text != "掃描與傳送設定")
                throw new InvalidOperationException("Expected a single station entry in the compact settings menu");
            using (var enrolled = new SmtStationDialog(new CollectorOptions {
                Edge = new EdgeOptions { MqttEnabled = true, ManagedMqtt = true, MqttHost = "broker.example.invalid", MqttUsername = "test" }
            }, useSaved: false))
                if (!enrolled.MqttOnly) throw new InvalidOperationException("New SODA setup should not require a NAS URL");
            using (var station = new SmtStationDialog(new CollectorOptions {
                SmtStationPage = "http://nas.example.invalid/mes/SMT/html/smt_station_collector.html",
                Edge = new EdgeOptions { MqttEnabled = true, ManagedMqtt = true, MqttHost = "broker.example.invalid", MqttUsername = "test" },
                ScannerProfiles = new() {
                    new() { DeviceId = "S3", Transport = "serial", Role = "bottom", Host = "COM3" },
                    new() { DeviceId = "S4", Transport = "serial", Role = "top", Host = "COM4" }
                }
            }, useSaved: false))
            {
                station.ShowInTaskbar = false;
                station.Show();
                var stationSource = (ComboBox)station.Controls.Find("StationSource", true).Single();
                var stationMode = (ComboBox)station.Controls.Find("StationMode", true).Single();
                if (stationSource.Items.Count != 3) throw new InvalidOperationException("Expected USB, COM and Network");
                stationSource.SelectedIndex = 0;
                if (stationMode.SelectedIndex != 0 || !stationMode.Text.Contains("不過站"))
                    throw new InvalidOperationException("USB must open in preview");
                var grid = (DataGridView)station.Controls.Find("StationDevices", true).Single();
                var probe = station.Controls.Find("TestCom", true).Single();
                if (probe.Visible) throw new InvalidOperationException("COM test visible in USB settings");
                stationSource.SelectedItem = "COM";
                if (!probe.Visible || !grid.Columns["presence"]!.ReadOnly)
                    throw new InvalidOperationException("Missing COM test or presence column");
                stationMode.SelectedIndex = 1;
                var autoOpen = (CheckBox)station.Controls.Find("AutoOpenMes", true).Single();
                if (!autoOpen.Visible || !autoOpen.Checked)
                    throw new InvalidOperationException("Missing MES auto-open preference");
                stationSource.SelectedItem = "Network";
                if (stationMode.SelectedIndex != 0 || autoOpen.Visible || !grid.Columns.Contains("peer")) throw new InvalidOperationException("Network options missing");
                stationSource.SelectedItem = "COM";
                if (grid.Rows[0].Cells["role"].Value?.ToString() != "下掃" || grid.Rows[1].Cells["role"].Value?.ToString() != "上掃")
                    throw new InvalidOperationException("COM roles changed when switching source");
                station.PerformLayout();
                if (Environment.GetEnvironmentVariable("HF811_LAYOUT_TEST_OUTPUT") is { Length: > 0 } folder)
                {
                    Directory.CreateDirectory(folder);
                    using var picture = new Bitmap(station.Width, station.Height);
                    station.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
                    picture.Save(Path.Combine(folder, "station.png"));
                    stationMode.SelectedIndex = 1;
                    station.PerformLayout();
                    station.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
                    picture.Save(Path.Combine(folder, "station-mes.png"));
                    foreach (string source in new[] { "Network", "USB" })
                    {
                        stationSource.SelectedItem = source;
                        station.PerformLayout();
                        using var view = new Bitmap(station.Width, station.Height);
                        station.DrawToBitmap(view, new Rectangle(Point.Empty, view.Size));
                        view.Save(Path.Combine(folder, "station-" + source + ".png"));
                    }
                }
                var mes = (CheckBox)station.Controls.Find("SendMes", true).Single();
                var soda = (CheckBox)station.Controls.Find("SendMqtt", true).Single();
                stationSource.SelectedItem = "COM";
                stationMode.SelectedIndex = 1;
                soda.Checked = true;
                station.PerformLayout();
                if (!mes.Checked || !stationMode.Visible || station.MqttOnly || stationMode.SelectedIndex != 1 || !autoOpen.Visible)
                    throw new InvalidOperationException("Enabling MQTT changed the MES mode");
                if (Environment.GetEnvironmentVariable("HF811_LAYOUT_TEST_OUTPUT") is { Length: > 0 } both)
                {
                    using var view = new Bitmap(station.Width, station.Height);
                    station.DrawToBitmap(view, new Rectangle(Point.Empty, view.Size));
                    view.Save(Path.Combine(both, "station-both.png"));
                }
                stationSource.SelectedIndex = 0;
                mes.Checked = false;
                station.PerformLayout();
                var keepOthers = stationMode.Parent!.Controls.OfType<CheckBox>().Single();
                if (!keepOthers.Visible || keepOthers.Height < keepOthers.Font.Height ||
                    stationMode.Visible || !station.MqttOnly || stationSource.Text != "USB")
                    throw new InvalidOperationException("MQTT destination must preserve scanner and hide Web API controls");
                if (Environment.GetEnvironmentVariable("HF811_LAYOUT_TEST_OUTPUT") is { Length: > 0 } path)
                {
                    using var view = new Bitmap(station.Width, station.Height);
                    station.DrawToBitmap(view, new Rectangle(Point.Empty, view.Size));
                    view.Save(Path.Combine(path, "station-MQTT.png"));
                }
                mes.Checked = true;
                soda.Checked = false;
                if (stationMode.SelectedIndex != 0 || !stationMode.Visible)
                    throw new InvalidOperationException("Returning to Web API must use preview mode");
                station.Hide();
            }
            form.SwitchPage(1);
            var save = form.Controls.Find("SaveDevicesAction", true).Single();
            if (save.Parent is not TableLayoutPanel devices || devices.GetRow(save) != 0)
                throw new InvalidOperationException("Settings save action not in first row");
            form.Apply(new CollectorOptions { ScannerProfiles = new() {
                new() { DeviceId = "UP", Transport = "serial", Role = "top", Host = "COM3" },
                new() { DeviceId = "LOW", Transport = "serial", Role = "bottom", Host = "COM4" } } });
            if (form._unifiedSummary.Items.Count != 2 || !form._networkNote.Text.Contains("上掃 COM3") ||
                !form._networkNote.Text.Contains("下掃 COM4"))
                throw new InvalidOperationException("Dual scanner role summary incorrect");
            form.Apply(new CollectorOptions());
            if (StateLabel("detected") == StateLabel("stopped") ||
                SummarizeDeviceHealth(new[] { "connected", "detected" }).Healthy)
                throw new InvalidOperationException("HID presence reported as scan confirmation");
            if (form._simulate.Visible || form._quickTest.Visible)
                throw new InvalidOperationException("Legacy configuration exposed simulation tools without choosing test mode");
            form.SwitchPage(3);
            if (form.Controls.Find("EdgeDevicesAction", true).Length != 1) throw new InvalidOperationException("Missing device entry");
            if (form.Controls.Find("EdgeSettingsAction", true).Length != 1) throw new InvalidOperationException("Missing SODA configuration entry");
            foreach (string action in new[] { "SaveSyncAction", "ProbeServerAction" })
            {
                var button = form.Controls.Find(action, true).Single();
                if (!button.Visible || button.Parent is not TableLayoutPanel table || table.GetRow(button) != 0)
                    throw new InvalidOperationException("Sync action not in the top row: " + action);
            }
            form._showLegacy.Checked = true;
            form._transportChoice.SelectedIndex = 2;
            if (form._serverUrl.Text != "mqtt://127.0.0.1:1883") throw new InvalidOperationException("MQTT preset failed");
            form._serverUrl.Text = "mqtts://broker.example:8883";
            if (form._transportChoice.SelectedIndex != 1) throw new InvalidOperationException("Pasted transport did not update selection");
            form._showSecret.Checked = true;
            if (form._serverKey.UseSystemPasswordChar) throw new InvalidOperationException("Password visibility toggle failed");
            form._showSecret.Checked = false;
            if (!form._serverKey.UseSystemPasswordChar) throw new InvalidOperationException("Password masking failed");
            if (!form._maintenanceButton.Enabled) throw new InvalidOperationException("Maintenance should be available while stopped");
            form._maintenanceBusy = true;
            form.UpdateButtons();
            if (form._maintenanceButton.Enabled || form._toggle.Enabled || form._simulate.Enabled)
                throw new InvalidOperationException("Maintenance lifecycle guard failed");
            form._maintenanceBusy = false;
            form.UpdateButtons();
            form.SetConfigurationEditable(false);
            if (form._host.Enabled || form._serverUrl.Enabled || form._transportChoice.Enabled) throw new InvalidOperationException("Settings lock failed");
            form.SetConfigurationEditable(true);
            if (!form._host.Enabled || !form._serverUrl.Enabled) throw new InvalidOperationException("Settings unlock failed");
            form._mode.SelectedItem = "listen";
            if (form.Controls.Find("DiscoverTcp", true).Single().Enabled) throw new InvalidOperationException("Listen discovery must be disabled");
            form._mode.SelectedItem = "connect";
            if (!form.Controls.Find("DiscoverTcp", true).Single().Enabled) throw new InvalidOperationException("Connect discovery must be enabled");
            if (SummarizeDeviceHealth(new[] { "connected", "retrying" }).Healthy) throw new InvalidOperationException("Partial outage reported healthy");
            if (!SummarizeDeviceHealth(new[] { "connected", "connected" }).Healthy) throw new InvalidOperationException("Connected devices reported unhealthy");
            foreach (Size size in new[] { new Size(1100, 740), new Size(1024, 640), new Size(900, 620), new Size(820, 600) })
            {
                form.Size = size;
                foreach (int page in new[] { 0, 1, 2, 3 })
                {
                    form.SwitchPage(page);
                    form.PerformLayout();
                    Application.DoEvents();
                    form.AssertScanHeaderViewport();
                    if (page == 0)
                    {
                        if (!form._scanGrid.Visible || form._scanGrid.Height < 100 || form._overviewPage!.AutoScroll)
                            throw new InvalidOperationException("Barcode list is not visible without scrolling the page");
                    }
                    if (page == 3)
                    {
                        form.AssertTextFits("CredentialState", "ShowSecret", "TransportHelp", "SyncWarning");
                        form.AssertCountersFit(form._syncPending, form._syncSynced, form._syncRejected);
                    }
                    string? output = Environment.GetEnvironmentVariable("HF811_LAYOUT_TEST_OUTPUT");
                    if (!string.IsNullOrWhiteSpace(output))
                    {
                        Directory.CreateDirectory(output);
                        using var bitmap = new Bitmap(form.Width, form.Height);
                        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        bitmap.Save(Path.Combine(output, $"layout-{size.Width}x{size.Height}-page{page}.png"),
                            System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
            }
            form.Hide();
        }
        finally { form._timer.Dispose(); form._tray.Dispose(); }
    }

    private void AssertCountersFit(params Label[] counters)
    {
        foreach (var counter in counters)
        {
            string original = counter.Text;
            Font originalFont = counter.Font;
            try
            {
                // Reproduce enlarged Windows fonts even on a 96-DPI CI desktop.
                using var enlarged = new Font(originalFont.FontFamily, originalFont.Size * 1.5f, originalFont.Style);
                counter.Font = enlarged;
                counter.Text = "0";
                counter.Parent!.PerformLayout();
                AssertTextFits(counter.Name);
                var parent = counter.Parent!;
                var caption = parent.Controls.OfType<Label>().Single(x => x != counter);
                if (counter.Bottom > caption.Top || caption.Bottom > parent.ClientSize.Height ||
                    counter.Bottom > parent.ClientSize.Height)
                    throw new InvalidOperationException("Counter layout overlaps: " + counter.Name);
            }
            finally { counter.Font = originalFont; counter.Text = original; counter.Parent!.PerformLayout(); }
        }
    }

    private void AssertTextFits(params string[] names)
    {
        foreach (string name in names)
        {
            var control = Controls.Find(name, true).Single();
            // Measure real text at runner DPI and current width, including wrapped lines.
            int availableWidth = control.ClientSize.Width - control.Padding.Horizontal;
            if (control is CheckBox) availableWidth -= Math.Max(18, control.Font.Height);
            if (availableWidth <= 0 || control.ClientSize.Height <= 0)
                throw new InvalidOperationException($"Layout has zero-sized control: {name}");
            var required = TextRenderer.MeasureText(control.Text, control.Font,
                new Size(availableWidth, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            if (required.Height > control.ClientSize.Height - control.Padding.Vertical)
                throw new InvalidOperationException($"Clipped text: {name}, required {required.Height}, actual {control.ClientSize.Height}, DPI {DeviceDpi}");
        }
    }

    private void CopyDiagnosticLog()
    {
        if (string.IsNullOrWhiteSpace(_logs.Text)) return;
        try
        {
            Clipboard.SetText(_logs.Text);
            MessageBox.Show(this, "已複製目前畫面日誌。分享前請確認不包含內部設備資訊。", "複製日誌");
        }
        catch (Exception ex) { ReportError("複製日誌失敗", ex); }
    }
}
