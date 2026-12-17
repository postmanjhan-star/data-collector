using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class StationSessionDialog
{
    internal static void CheckScanList()
    {
        var inputs = new StationInputs(new StationChoices
        {
            Url = "http://station.example.invalid/smt_station_collector.html",
            Source = "COM", Com = new() { new(true, "COM3", "manual", "115200", "lf") }
        }, true);
        using var store = ScanStore.Preview(1500);
        var id = inputs.Config.ScannerProfiles.Single().DeviceId;
        store.SetDeviceState(id, "connected");
        store.Save("OTHER"u8.ToArray(), id, "serial:COM4");
        store.Save("PCB-001"u8.ToArray(), id, "serial:COM3");
        store.Save("PCB-001"u8.ToArray(), id, "serial:COM3");
        store.Save("NOREAD"u8.ToArray(), id, "serial:COM3");
        store.Save("PCB-002"u8.ToArray(), id, "serial:COM3");
        var mqtt = new Settings { Edge = new EdgeOptions { MqttEnabled = true, ManagedMqtt = true, TestMode = false } };
        using var window = new StationSessionDialog(null, store, false, inputs, mqtt);
        // Layout only. Never open a real port, launch a browser or connect to MQTT.
        window.Shown -= window.StartSession;
        window.ShowInTaskbar = false;
        window.Show();
        window._status.Text = "正式模式 · 網頁已連線";
        var grid = (DataGridView)window.Controls.Find("RecentScans", true).Single();
        var full = (TextBox)window.Controls.Find("FullBarcode", true).Single();
        var search = (TextBox)window.Controls.Find("ScanSearch", true).Single();
        var follow = (CheckBox)window.Controls.Find("FollowLatest", true).Single();
        string Cell(int i, string key) => grid.Rows[i].Cells[key].Value?.ToString() ?? "";
        if (!grid.Visible || grid.RowCount != 4 || Cell(0, "Barcode") != "PCB-002" || full.Text != "PCB-002" ||
            !Cell(0, "Source").Contains("COM3") || Cell(0, "Delivery") != "待確認" ||
            Cell(1, "Result") != "讀取失敗" || Cell(2, "Result") != "重複")
            throw new Exception("Station scan history missing, out of order or incorrectly scoped");
        foreach (var scan in store.RecentScans()) store.MarkMqttDelivered(scan.EventId);
        window.RefreshScans();
        if (Cell(0, "Delivery") != "已確認" || grid.RowCount != 4)
            throw new Exception("Station receipt did not refresh in place");
        search.Text = "pcb-001";
        if (grid.RowCount != 2) throw new Exception("Station search lost duplicates");
        follow.Checked = false;
        store.Save("PCB-003"u8.ToArray(), id, "serial:COM3");
        window.RefreshScans();
        if (full.Text != "PCB-001") throw new Exception("Paused scan selection changed");
        ((Button)window.Controls.Find("BackToLatest", true).Single()).PerformClick();
        if (!follow.Checked || grid.RowCount != 5 || full.Text != "PCB-003")
            throw new Exception("Station follow latest failed");
        window.Controls.Find("DeliverySummary", true).Single().Text = DeliverySummary("SODA 已連線", store.MqttCounts());
        foreach (string name in new[] { "session", "session-small" })
        {
            if (name == "session-small") window.Size = window.MinimumSize;
            window.PerformLayout();
            Application.DoEvents();
            if (Environment.GetEnvironmentVariable("HF811_LAYOUT_TEST_OUTPUT") is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
                using var view = new Bitmap(window.Width, window.Height);
                window.DrawToBitmap(view, new Rectangle(Point.Empty, view.Size));
                view.Save(Path.Combine(folder, name + ".png"));
            }
            if (grid.DisplayedRowCount(false) < 3 || !grid.Visible || full.Width < 250)
                throw new Exception($"Station scan history clipped at {window.Size}, grid {grid.Size}, selection {full.Width}");
        }
        window.Hide();
        using var preview = new StationScanList(null, false);
        for (int i = 0; i < 201; i++) preview.Preview($"USB-{i}", "USB scanner-1");
        var previewRows = (DataGridView)preview.Controls.Find("RecentScans", true).Single();
        if (previewRows.RowCount != 200 || previewRows.Rows[0].Cells["Barcode"].Value?.ToString() != "USB-200" ||
            previewRows.Rows[0].Cells["Delivery"].Value?.ToString() != "僅預覽" || store.RecentScans().Count != 6)
            throw new Exception("Preview history must stay bounded and isolated from the station store");
        window._stop.Dispose();
        window._timer.Dispose();
    }
}
