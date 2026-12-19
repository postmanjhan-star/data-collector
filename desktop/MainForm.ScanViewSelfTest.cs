using System.Drawing;
using System.Globalization;
using System.Text;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private const string ScanTestUpper = "UPPER-01";
    private const string ScanTestLower = "LOWER-01";

    private static void CheckStationMainWindow()
    {
        using var form = new MainForm(false, layoutTest: true);
        try
        {
            var saved = new StationChoices { Source = "COM", Destination = "mes", MqttTestMode = false,
                Url = "http://station.example.invalid/smt_station_collector.html",
                Com = new() { new(true, "COM3", "manual", "115200", "lf") } };
            var inputs = new StationInputs(saved, true);
            var id = inputs.Config.ScannerProfiles.Single().DeviceId;
            var mqtt = new Settings { Edge = new EdgeOptions { MqttEnabled = true, ManagedMqtt = true, TestMode = false } };
            form.ShowInTaskbar = false;
            form.Show();
            using (var entry = new OperatorEntryDialog("MES 正式過站　＋　MQTT 正式"))
            {
                entry.Show(form);
                var field = (TextBox)entry.Controls.Find("OperatorId", true).Single();
                AssertScanView(field.Text == "" && !OperatorEntryDialog.Valid(" ") && !OperatorEntryDialog.Valid("X\n")
                    && OperatorEntryDialog.Valid("00123") && OperatorEntryDialog.Valid("A-52"), "Operator validation");
                field.Text = "PRODUCT";
                entry.AcceptButton!.PerformClick();
                entry.RejectScan();
                AssertScanView(entry.OperatorId == null && field.Text == "", "A product scan accepted as staff ID");
                field.Text = "00123";
                entry.PerformLayout();
                if (Environment.GetEnvironmentVariable("HF811_LAYOUT_TEST_OUTPUT") is { Length: > 0 } folder)
                {
                    using var shot = new Bitmap(entry.Width, entry.Height);
                    entry.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size));
                    shot.Save(Path.Combine(folder, "operator-entry.png"));
                }
                entry.CancelButton!.PerformClick();
                AssertScanView(entry.OperatorId == null, "Cancelled operator was retained");
            }
            using (var login = new OperatorEntryDialog("MES 正式過站"))
            using (var timeout = new System.Windows.Forms.Timer { Interval = 4000 })
            {
                timeout.Tick += (_, _) => login.Close();
                login.Shown += (_, _) =>
                {
                    timeout.Start();
                    login.Controls.Find("OperatorId", true).Single().Text = " 00123 ";
                    login.AcceptButton!.PerformClick();
                };
                AssertScanView(login.ShowDialog(form) == DialogResult.OK && login.OperatorId == "00123",
                    "Operator confirmation must preserve leading zeros");
            }
            form._store = ScanStore.Preview(1500, "00123");
            var store = form._store;
            store.SetDeviceState(id, "connected");
            store.Save("OTHER"u8.ToArray(), id, "serial:COM4");
            store.Save("PCB-001"u8.ToArray(), id, "serial:COM3");
            store.Save("PCB-001"u8.ToArray(), id, "serial:COM3");
            store.Save("NOREAD"u8.ToArray(), id, "serial:COM3");
            store.Save("PCB-002"u8.ToArray(), id, "serial:COM3");
            form._stationActive = form._stationProduction = true;
            form._stationProfiles = inputs.Config.ScannerProfiles;
            form._stationServer = new SmtStationServer(inputs, store, false);
            form._activeDeviceIds = new[] { id };
            form._activeEdgeConfig = mqtt;
            form._collectorCts = new CancellationTokenSource();
            form._collectorTask = Task.CompletedTask;
            form.SwitchPage(0);
            form._barcodeSearch.Text = "previous-shift-filter";
            form.BeginScanFeed(mqtt);
            form.UpdateButtons();
            store.ReportSerial(id, 14, "收到 CR，等待 LF 結尾");
            var report = SerialCheckDialog.Describe(inputs.Config.ScannerProfiles, store);
            AssertScanView(report.Contains("COM3") && report.Contains("14 B") && report.Contains("5 筆") &&
                report.Contains("等待 LF") && !report.Contains("PCB-"), "Offline COM report must contain counts only");
            form.RefreshCounters();
            AssertScanView(form._barcodeSearch.Text == "" && form._scanHelp.Text.Contains("COM3") &&
                form._scanHelp.Text.Contains("14 B") && form._scanHelp.Text.Contains("等待 LF"), "Missing COM input diagnostics");
            store.ReportSerial(id, 1);
            form.RefreshCounters();
            AssertScanView(form._scanHelp.Text.Contains("15 B") && !form._scanHelp.Text.Contains("等待 LF"),
                "COM input warning did not clear");
            form._launchPending = true;
            AssertScanView(!form.TakePageLaunch(false, false) && form.TakePageLaunch(true, false) &&
                !form.TakePageLaunch(true, false), "Only open the page once when the station is ready");
            form._launchPending = true;
            AssertScanView(!form.TakePageLaunch(true, true) && !form.TakePageLaunch(true, false),
                "An existing client or a dropped connection must not open more tabs");
            var grid = form._scanGrid;
            string Cell(int row, string key) => grid.Rows[row].Cells[key].Value?.ToString() ?? "";
            AssertScanView(form.Visible && form._stationInfo.Visible && form._stationInfo.Text.Contains("MES 正式") &&
                form._environmentBadge.Text == "SODA 正式" && form._toggle.Text == "暫停收集" &&
                grid.Visible && grid.RowCount == 4 && Cell(0,"Barcode") == "PCB-002" &&
                Cell(0,"Source").Contains("COM3") && Cell(0,"Delivery") == "待確認" &&
                Cell(1,"Result") == "讀取失敗" && Cell(2,"Result") == "重複", "Station not integrated with the main scan view");
            foreach (var scan in store.RecentScans()) store.MarkMqttDelivered(scan.EventId);
            form.RefreshCounters();
            AssertScanView(Cell(0,"Delivery") == "SODA 已確認", "Station ACK missing from main window");
            form._barcodeSearch.Text = "pcb-001";
            AssertScanView(grid.RowCount == 2, "Search lost duplicates");
            form._barcodeSearch.Clear();
            form.PauseScanDisplay();
            store.Save("PCB-003"u8.ToArray(), id, "serial:COM3");
            form.RefreshCounters();
            AssertScanView(grid.RowCount == 4, "Paused display changed");
            form._latestScansButton.PerformClick();
            AssertScanView(grid.RowCount == 5 && form._selectedBarcode.Text == "PCB-003", "Follow latest failed");
            foreach (var size in new[] { new Size(1100,740), new Size(820,600) })
            {
                form.Size = size;
                form.PerformLayout();
                Application.DoEvents();
                form.ShowStationLink(true, true);
                form.AssertScanHeaderViewport();
                AssertScanView(!form._simulatorTools.Visible && form._stationInfo.Text.Contains("工號 00123") &&
                    form._testTools.GetChildAtPoint(new Point(16, 12)) == form._stationInfo,
                    "MES connection status obscured by simulator controls");
                AssertScanView(grid.DisplayedRowCount(false) >= 3, "Station scan grid clipped");
                CaptureScanViewLayout(form, "station", size, size, 100, "PASS");
            }
            form.ToggleCollectionAsync().GetAwaiter().GetResult();
            AssertScanView(form._collectorCts == null && !form._stationActive && form._stationServer == null &&
                form._toggle.Text == "繼續收集" && grid.RowCount == 5 && form.CanMaintainData, "Pausing failed to release station");
            form._barcodeSearch.Text = "PCB-002";
            AssertScanView(grid.RowCount == 1 && Cell(0, "Source").Contains("COM3") &&
                Cell(0, "Delivery") == "SODA 已確認", "Paused feed lost device or receipt information");
        }
        finally { DisposeScanViewTestResources(form); }
    }
    private static readonly string ScanTestLongBarcode = "PCB-LONG-上下-'\"-" + new string('X', 240);

    // This is a UI/storage integration check. It never starts a receiver, opens
    // a COM/HID device, uploads scans, saves user configuration or uses Clipboard.
    internal static void RunScanViewSelfTest()
    {
        string folder = Path.Combine(Path.GetTempPath(), "hf811-scan-view-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            CheckScanViewBehavior(folder);
            foreach (bool testMode in new[] { false, true })
                foreach (float scale in new[] { 1f, 1.25f, 1.5f })
                    CheckScanViewLayouts(folder, testMode, scale);
        }
        finally
        {
            try { Directory.Delete(folder, true); }
            catch (IOException) { /* Windows AV may temporarily hold a SQLite file. */ }
        }
    }

    private static CollectorOptions ScanViewTestOptions(string path, bool testMode) => new()
    {
        DatabasePath = path,
        CollectorId = "UI-SELFTEST",
        DedupWindowMs = 60000,
        Edge = new EdgeOptions { TestMode = testMode, PrimaryTcpEnabled = false },
        ScannerProfiles = new()
        {
            new() { DeviceId = ScanTestUpper, Role = "top", Transport = "serial", Host = "COM3", BaudRate = 9600 },
            new() { DeviceId = ScanTestLower, Role = "bottom", Transport = "serial", Host = "COM4", BaudRate = 9600 }
        }
    };

    private static void SeedScanViewTestStore(ScanStore store)
    {
        store.Save("PCB-SHARED"u8.ToArray(), ScanTestLower, "serial:COM4");
        store.Save("PCB-SHARED"u8.ToArray(), ScanTestUpper, "serial:COM3");
        store.Save("PCB-SHARED"u8.ToArray(), ScanTestUpper, "serial:COM3");
        store.Save("NOREAD"u8.ToArray(), ScanTestLower, "serial:COM4");
        store.Save(Encoding.UTF8.GetBytes(ScanTestLongBarcode), ScanTestUpper, "serial:COM3");
        store.Save("PCB-LOWER-0006"u8.ToArray(), ScanTestLower, "serial:COM4");
        store.Save("PCB-UPPER-0007"u8.ToArray(), ScanTestUpper, "serial:COM3");
        store.SetDeviceState(ScanTestUpper, "connected");
        store.SetDeviceState(ScanTestLower, "connected");
    }

    private static void AttachScanViewTestStore(MainForm form, CollectorOptions options)
    {
        options.Validate();
        form.Apply(options);
        form._store = new ScanStore(options.DatabasePath, options.DedupWindowMs, options.NoReadValue);
        SeedScanViewTestStore(form._store);
        // A lifecycle marker only: there are deliberately no running workers.
        form._collectorCts = new CancellationTokenSource();
        form._collectorTask = Task.CompletedTask;
        form._activeDeviceIds = options.ScannerProfiles.Select(p => p.DeviceId).ToArray();
        var settings = options.ToCore();
        form._activeEdgeConfig = settings;
        form.BeginScanFeed(settings);
        form.UpdateButtons();
        form.RefreshCounters();
    }

    private static void CheckScanViewBehavior(string folder)
    {
        using var form = new MainForm(false, layoutTest: true);
        try
        {
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();
            AssertScanView(form._edge is null && !form._simulate.Visible && !form._quickTest.Visible,
                "Legacy settings must not silently expose test actions");

            var production = ScanViewTestOptions(Path.Combine(folder, "behavior-production.sqlite3"), false);
            production.SyncEnabled = true;
            production.ServerUrl = "https://receiver.example/api/v1/collector/scans/batch";
            AttachScanViewTestStore(form, production);
            form.SwitchPage(0);
            form.PerformLayout();
            Application.DoEvents();
            AssertScanView(form._environmentBadge.Text == "收集 正式" && !form._testTools.Visible &&
                !form._simulate.Visible && !form._quickTest.Visible && form._toggle.Visible && form._toggle.Text == "暫停收集",
                "Production view must show its active mode and a single stop action");
            AssertScanView(!form._environmentChoice.Enabled && !form._applyEnvironmentButton.Enabled,
                "Mode changes must be locked while collecting");
            AssertScanView(form._scanGrid.Rows.Count == 7 && form._shownScans.Count == 7,
                "Every persisted scan must be visible in the recent list");

            var shown = form._scanGrid.Rows.Cast<DataGridViewRow>().Select(r => (RecentScan)r.Tag!).ToArray();
            AssertScanView(shown.Select(r => r.EventId).Distinct().Count() == 7 &&
                shown.Zip(shown.Skip(1), (a, b) => a.Id > b.Id).All(v => v),
                "Grid rows must preserve scan identities in newest-first order");
            foreach (DataGridViewRow row in form._scanGrid.Rows)
            {
                var scan = (RecentScan)row.Tag!;
                string role = scan.DeviceId == ScanTestUpper ? "上掃" : "下掃";
                AssertScanView(row.Cells["Source"].Value?.ToString() == role + " · " + scan.DeviceId &&
                    row.Cells["Source"].ToolTipText.Contains(scan.SourceAddress, StringComparison.Ordinal),
                    "Each scan must keep the correct role, device ID and endpoint");
                AssertScanView(row.Cells["Result"].Value?.ToString() ==
                    (scan.IsNoRead ? "讀取失敗" : scan.IsDuplicate ? "重複" : "已讀取"),
                    "Duplicate and NOREAD results must be shown on their own scan rows");
            }
            AssertScanView(shown.Count(r => r.Barcode == "PCB-SHARED") == 3 &&
                shown.Single(r => r.DeviceId == ScanTestLower && r.Barcode == "PCB-SHARED").IsDuplicate == false,
                "Upper/lower scans of the same barcode must not overwrite each other");
            AssertScanView(form._latestDeviceControls[ScanTestUpper].Barcode.Text == "PCB-UPPER-0007" &&
                form._latestDeviceControls[ScanTestLower].Barcode.Text == "PCB-LOWER-0006",
                "Each scanner must have its own latest barcode summary");

            SelectScanViewTestRow(form, scan => scan.Barcode == ScanTestLongBarcode);
            AssertScanView(form._selectedBarcode.Text == ScanTestLongBarcode && form._copyBarcode.Enabled,
                "The selected barcode must remain complete, including long/Unicode content");
            SelectScanViewTestRow(form, scan => scan.IsNoRead);
            AssertScanView(form._selectedBarcode.Text.Length == 0 && !form._copyBarcode.Enabled,
                "NOREAD must not be offered as a valid barcode to copy");

            form._barcodeSearch.Text = "pcb-shared";
            AssertScanView(form._scanGrid.Rows.Count == 3,
                "Barcode search must match all occurrences without case sensitivity");
            form._scanSource.SelectedItem = form._scanSource.Items.Cast<ScanSourceItem>()
                .Single(s => s.DeviceId == ScanTestLower);
            AssertScanView(form._scanGrid.Rows.Count == 1 &&
                ((RecentScan)form._scanGrid.Rows[0].Tag!).DeviceId == ScanTestLower,
                "Source and barcode filters must combine correctly");
            form._barcodeSearch.Text = "does-not-exist";
            AssertScanView(form._scanGrid.Rows.Count == 0 && form._selectedBarcode.Text.Length == 0 &&
                !form._copyBarcode.Enabled,
                "An empty filter result must clear stale selected-barcode content");
            form._barcodeSearch.Clear();
            form._scanSource.SelectedIndex = 0;
            AssertScanView(form._scanGrid.Rows.Count == 7, "Clearing filters must restore recent scans");

            CheckScanViewDeliveryEvidence(form, production.ToCore());

            form._followScans.Checked = true;
            form.RefreshScanFeed();
            SelectScanViewTestRow(form, scan => scan.Barcode == ScanTestLongBarcode);
            form.PauseScanDisplay();
            long[] pausedIds = form._scanGrid.Rows.Cast<DataGridViewRow>().Select(r => ((RecentScan)r.Tag!).Id).ToArray();
            string oldUpper = form._latestDeviceControls[ScanTestUpper].Barcode.Text;
            form._store!.Save("PCB-AFTER-PAUSE"u8.ToArray(), ScanTestUpper, "serial:COM3");
            form.RefreshCounters();
            AssertScanView(!form._followScans.Checked && form._store.RecentScans(1).Single().Barcode == "PCB-AFTER-PAUSE" &&
                form._recentScans.Count == 8 &&
                form._scanGrid.Rows.Cast<DataGridViewRow>().Select(r => ((RecentScan)r.Tag!).Id).SequenceEqual(pausedIds),
                "Pausing the display must preserve the grid while collection still stores new scans");
            AssertScanView(form._selectedBarcode.Text == ScanTestLongBarcode &&
                form._latestDeviceControls[ScanTestUpper].Barcode.Text == oldUpper,
                "A paused display must not replace the operator's selected or latest-summary barcode");

            // The task is already complete, so this exercises the real stop cleanup
            // synchronously without waiting on network/hardware or an async worker.
            form.StopCollectorAsync().GetAwaiter().GetResult();
            AssertScanView(form._collectorCts is null && form._store is null && form._toggle.Visible && form._toggle.Text == "繼續收集" &&
                form._scanGrid.Rows.Count == 7 && form._scanScope.Text.Contains("已暫停", StringComparison.Ordinal),
                "Stopping collection must keep the last displayed scans available to inspect");
            form._followScans.Checked = true;
            AssertScanView(form._scanGrid.Rows.Count == 8 &&
                ((RecentScan)form._scanGrid.Rows[0].Tag!).Barcode == "PCB-AFTER-PAUSE" &&
                form._latestDeviceControls[ScanTestUpper].Barcode.Text == "PCB-AFTER-PAUSE" &&
                form._selectedBarcode.Text == "PCB-AFTER-PAUSE",
                "Resuming after stop must update the grid and per-device summary from the final snapshot");

            var testing = ScanViewTestOptions(Path.Combine(folder, "behavior-test.sqlite3"), true);
            form.Apply(testing);
            form.UpdateButtons();
            AssertScanView(form._scanGrid.Rows.Count == 0 && form._recentScans.Count == 0 &&
                form._shownScans.Count == 0 && form._latestByDevice.Count == 0 &&
                form._selectedBarcode.Text.Length == 0 && form._scanSettingsSnapshot is null,
                "Applying another environment must clear the previous environment's display snapshot");
            AssertScanView(form._environmentBadge.Text == "收集 測試" && form._testTools.Visible &&
                form._simulate.Visible && form._quickTest.Visible,
                "Test mode must explicitly show its test-only tools");
            form._environmentChoice.SelectedItem = form._environmentChoice.Items.Cast<EnvironmentChoice>()
                .Single(c => c.Mode == CollectorEnvironmentMode.Production);
            AssertScanView(form._environmentBadge.Text == "收集 測試" && form._simulate.Visible && form._edge!.TestMode,
                "An unapplied mode dropdown must not change the active UI or environment");
            form.Apply(production);
            form.UpdateButtons();
            AssertScanView(form._environmentBadge.Text == "收集 正式" && !form._testTools.Visible && !form._simulate.Visible,
                "Applying production mode must remove the test-only controls again");
            form._edge!.ManagedMqtt = form._edge.MqttEnabled = true;
            form._edge.TestMode = true;
            form.RefreshOperatorMode();
            AssertScanView(form._environmentBadge.Text == "SODA 測試", "SODA test status must be explicit");
            form._stationActive = true;
            AssertScanView(!form.CanMaintainData, "Never allow an installation during a station session");
        }
        finally { DisposeScanViewTestResources(form); }
    }

    private static void CheckScanViewDeliveryEvidence(MainForm form, Settings httpSettings)
    {
        var store = form._store!;
        var saved = store.RecentScans();
        string ackedId = saved.Single(s => s.DeviceId == ScanTestUpper && s.Barcode == "PCB-SHARED" && !s.IsDuplicate).EventId;
        string rejectedId = saved.Single(s => s.IsDuplicate).EventId;
        string retryId = saved.Single(s => s.DeviceId == ScanTestLower && s.Barcode == "PCB-SHARED").EventId;
        string mqttId = saved.Single(s => s.Barcode == ScanTestLongBarcode).EventId;
        var submitted = store.PendingBatch(20).Where(s => new[] { ackedId, rejectedId, retryId }.Contains(s.EventId)).ToList();
        store.AcceptReceipt(submitted, new UploadReceipt(new() { ackedId }, new() { new UploadRejected(rejectedId, "fixture rejection") }));
        store.MarkMqttDelivered(mqttId);
        form.RefreshScanFeed();
        var rows = store.RecentScans();
        var acked = rows.Single(s => s.EventId == ackedId);
        var rejected = rows.Single(s => s.EventId == rejectedId);
        var retry = rows.Single(s => s.EventId == retryId);
        var mqtt = rows.Single(s => s.EventId == mqttId);
        var pending = rows.Single(s => s.Barcode == "PCB-UPPER-0007");
        AssertScanView(ScanDeliveryLabel(acked, httpSettings) == "已存本機 · 伺服器已確認" &&
            ScanDeliveryLabel(rejected, httpSettings) == "已存本機 · 伺服器拒收" &&
            ScanDeliveryLabel(retry, httpSettings) == "已存本機 · 待重試" &&
            ScanDeliveryLabel(pending, httpSettings) == "已存本機 · 待同步",
            "The scan view must distinguish confirmed, rejected, retrying and pending server receipts");
        var rejectedGridRow = form._scanGrid.Rows.Cast<DataGridViewRow>()
            .Single(r => ((RecentScan)r.Tag!).EventId == rejectedId);
        AssertScanView(rejectedGridRow.Cells["Delivery"].Value?.ToString() == "已存本機 · 伺服器拒收" &&
            rejectedGridRow.Cells["Delivery"].ToolTipText == "fixture rejection",
            "A receipt rejection and its reason must reach the actual scan grid");

        var legacyMqtt = new Settings { EdgeConfiguration = new EdgeOptions { MqttEnabled = true, ManagedMqtt = false } };
        var managedMqtt = new Settings { EdgeConfiguration = new EdgeOptions { MqttEnabled = true, ManagedMqtt = true } };
        AssertScanView(ScanDeliveryLabel(mqtt, legacyMqtt) == "已存本機 · Broker 已收" &&
            ScanDeliveryLabel(mqtt, managedMqtt) == "已存本機 · SODA 已確認" &&
            ScanDeliveryLabel(acked, legacyMqtt) == "已存本機 · 待確認" &&
            ScanDeliveryLabel(acked, managedMqtt) == "已存本機 · 待確認",
            "Broker PUBACK, SODA confirmation and a different transport's receipt must remain distinct");
        var nasPending = mqtt with { NasRequired = true, NasDelivered = false };
        var nasComplete = nasPending with { NasDelivered = true };
        var nasOnly = pending with { NasRequired = true, NasDelivered = true };
        AssertScanView(ScanDeliveryLabel(nasPending, managedMqtt) == "已存本機 · SODA 已收 · NAS 待確認" &&
            ScanDeliveryLabel(nasComplete, managedMqtt) == "已存本機 · SODA 已收 · NAS 已收" &&
            ScanDeliveryLabel(nasOnly, managedMqtt) == "已存本機 · SODA 待確認 · NAS 已收" &&
            ScanDeliveryLabel(nasPending, new Settings()).Contains("NAS 待確認（同步停用）"),
            "Independent NAS/SODA receipts or pending evidence after disabling sync were lost");
        var localOnly = new Settings();
        AssertScanView(ScanDeliveryLabel(pending, localOnly) == "已存本機 · 未啟用同步" &&
            ScanDeliveryLabel(acked, localOnly) == "已存本機 · 已有伺服器回執" &&
            ScanDeliveryLabel(rejected, localOnly) == "已存本機 · 曾被伺服器拒收" &&
            ScanDeliveryLabel(mqtt, localOnly) == "已存本機 · 已有傳送回執",
            "Disabling synchronization must preserve historical receipt evidence without inventing new confirmation");
    }

    private static void CheckScanViewLayouts(string folder, bool testMode, float scale)
    {
        string mode = testMode ? "test" : "production";
        int percent = (int)Math.Round(scale * 100);
        foreach (var baseline in new[] { new Size(1100, 740), new Size(900, 620), new Size(820, 600) })
        {
            // A new form per case avoids carrying scaled minimum/preferred sizes
            // from an earlier, larger window into the next viewport check.
            using var form = new MainForm(false, layoutTest: true);
            var requested = new Size((int)Math.Round(baseline.Width * scale), (int)Math.Round(baseline.Height * scale));
            string outcome = "NOT_RUN";
            string caseName = $"{mode}, baseline {baseline.Width}x{baseline.Height}, manual Control.Scale {percent}%";
            try
            {
                var options = ScanViewTestOptions(Path.Combine(folder,
                    $"layout-{mode}-{baseline.Width}x{baseline.Height}-{percent}.sqlite3"), testMode);
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = SystemInformation.WorkingArea.Location;
                AttachScanViewTestStore(form, options);
                form.SwitchPage(0);
                form.Size = baseline;
                // Manual Control.Scale is geometry/layout stress only. It does
                // not simulate an OS DPI switch or verify scaled font metrics.
                if (scale != 1f) form.Scale(new SizeF(scale, scale));
                form.Size = requested;
                form.Show();
                form.PerformLayout();
                form._scanLayout!.PerformLayout();
                Application.DoEvents();
                // Windows can cap an oversized top-level window to the runner's
                // desktop. Only its resulting client viewport is evidence of
                // visibility; the requested dimensions are never used as bounds.
                form.AssertScanHeaderViewport();
                foreach (Control control in new Control[] { form._scanGrid, form._selectedBarcode, form._copyBarcode,
                    form._barcodeSearch, form._scanSource, form._followScans, form._latestScansButton,
                    form._scanScope, form._scanTotals })
                    form.AssertScanControlInViewport(control, caseName);
                foreach (var latest in form._latestDeviceControls.Values)
                {
                    form.AssertScanControlInViewport(latest.Heading, caseName);
                    form.AssertScanControlInViewport(latest.Barcode, caseName);
                }
                AssertScanView(!form._overviewPage!.AutoScroll && form._scanGrid.DisplayedRowCount(false) >= 3,
                    $"Barcode list must show at least three whole rows within the actual form viewport: {caseName}");
                AssertScanView(form._testTools.Visible == testMode, $"Wrong mode tools: {caseName}");
                if (testMode)
                {
                    form.AssertScanControlInViewport(form._testTools, caseName);
                    form.AssertScanHeaderText(form._simulate);
                    form.AssertScanHeaderText(form._quickTest);
                }
                form._toggle.Text = "繼續收集";
                form.AssertScanHeaderViewport();
                form._toggle.Text = "暫停收集";
                outcome = "PASS";
            }
            catch (Exception ex)
            {
                outcome = "FAIL: " + ex.Message;
                throw;
            }
            finally
            {
                try { CaptureScanViewLayout(form, mode, baseline, requested, percent, outcome); }
                finally { DisposeScanViewTestResources(form); }
            }
        }
    }

    // Also used by the general page-layout test. Measuring a label's own text
    // cannot detect a 100px child row clipped by its 58px header parent.
    private void AssertScanHeaderViewport()
    {
        var header = Controls.Find("CollectorHeader", true).Single();
        AssertScanControlInViewport(header, "header");
        AssertScanControlInViewport(_status, "header status");
        AssertScanView(_toggle.Visible && _toggle.Text is "暫停收集" or "繼續收集", "Header must expose exactly one lifecycle action");
        foreach (var control in new[] { Controls.Find("AppHeading", true).Single(),
            (Control)_environmentBadge, _settingsMenuButton, _toggle })
            AssertScanHeaderText(control);
    }

    private void AssertScanHeaderText(Control control)
    {
        AssertScanControlInViewport(control, "header/action text");
        int border = control is Button button ? button.FlatAppearance.BorderSize * 2 : 0;
        var available = new Size(control.ClientSize.Width - control.Padding.Horizontal - border,
            control.ClientSize.Height - control.Padding.Vertical - border);
        var required = TextRenderer.MeasureText(control.Text, control.Font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        AssertScanView(required.Width <= available.Width && required.Height <= available.Height,
            $"Header/action text is clipped: {control.Name}/{control.Text}, text={required}, available={available}");
    }

    private void AssertScanControlInViewport(Control control, string context)
    {
        AssertScanView(control.Visible && control.Width > 0 && control.Height > 0,
            $"Missing or zero-sized control: {control.Name}/{control.GetType().Name}, {context}");
        var bounds = control.Parent is null ? control.RectangleToScreen(control.ClientRectangle)
            : control.Parent.RectangleToScreen(control.Bounds);
        bool reachedForm = false;
        for (Control? ancestor = control.Parent; ancestor != null; ancestor = ancestor.Parent)
        {
            var viewport = ancestor.RectangleToScreen(ancestor.ClientRectangle);
            AssertScanView(viewport.Contains(bounds),
                $"Control clipped by ancestor: {control.Name}/{control.GetType().Name}, ancestor={ancestor.Name}/{ancestor.GetType().Name}, " +
                $"control={bounds}, ancestor_client={viewport}, form_client={ClientSize}, {context}");
            if (ReferenceEquals(ancestor, this)) { reachedForm = true; break; }
        }
        AssertScanView(reachedForm, $"Control does not belong to the checked form: {control.Name}, {context}");
    }

    private static void CaptureScanViewLayout(MainForm form, string mode, Size baseline, Size requested, int percent, string outcome)
    {
        string? output = Environment.GetEnvironmentVariable("HF811_LAYOUT_TEST_OUTPUT");
        if (string.IsNullOrWhiteSpace(output) || !form.IsHandleCreated) return;
        Directory.CreateDirectory(output);
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        bitmap.Save(Path.Combine(output, $"scan-{mode}-{baseline.Width}x{baseline.Height}-scale{percent}.png"),
            System.Drawing.Imaging.ImageFormat.Png);
        File.AppendAllText(Path.Combine(output, "scan-view-layout.txt"),
            string.Format(CultureInfo.InvariantCulture,
                "{0} baseline_outer={1}x{2} manual_control_scale_geometry_stress={3}% requested_outer={4}x{5} " +
                "actual_outer={6}x{7} actual_client={8}x{9} window_adjusted={10} grid={11}x{12} whole_rows={13} " +
                "device_dpi={14} title_font_pt={15} result={16}{17}",
                mode, baseline.Width, baseline.Height, percent, requested.Width, requested.Height,
                form.Width, form.Height, form.ClientSize.Width, form.ClientSize.Height, form.Size != requested,
                form._scanGrid.Width, form._scanGrid.Height, form._scanGrid.DisplayedRowCount(false),
                form.DeviceDpi, form.Controls.Find("AppHeading", true).Single().Font.SizeInPoints, outcome, Environment.NewLine));
    }

    private static void SelectScanViewTestRow(MainForm form, Func<RecentScan, bool> predicate)
    {
        var row = form._scanGrid.Rows.Cast<DataGridViewRow>().Single(r => predicate((RecentScan)r.Tag!));
        form._scanGrid.CurrentCell = row.Cells["Barcode"];
        form.ShowSelectedScan();
    }

    private static void DisposeScanViewTestResources(MainForm form)
    {
        form.Hide();
        form._collectorCts?.Cancel();
        form._collectorCts?.Dispose();
        form._collectorCts = null;
        form._collectorTask = null;
        form._store?.Dispose();
        form._store = null;
        form._activeEdgeConfig = null;
        form._timer.Stop();
        form._timer.Dispose();
        form._tray.Visible = false;
        form._tray.Dispose();
    }

    private static void AssertScanView(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
