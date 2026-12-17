using System.Diagnostics;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed record UsbStation(string Url, string Id, string? Endpoint, string Framing, bool Production, string Role = "manual")
{
    internal static string? UniqueScanner(IEnumerable<string> paths)
    {
        var matches = paths.Where(LocalScannerDiscovery.IsBarcodeScanner).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    internal static UsbStation Preview(CollectorOptions cfg, string requested)
    {
        if (cfg.Edge?.TestMode != true || string.IsNullOrEmpty(cfg.SmtStationPage))
            throw new InvalidOperationException("請先設定 SMT 中間站網址，並使用測試模式。");
        var device = cfg.Edge.Devices.FirstOrDefault(d => d.Kind == "hid" && d.DeviceId == requested)
            ?? throw new InvalidOperationException("找不到已設定的 USB 掃描器。");
        var candidates = RawKeyboardWindow.ListKeyboards().Where(LocalScannerDiscovery.IsBarcodeScanner).ToList();
        string? selected = candidates.FirstOrDefault(p => p.Equals(device.Endpoint, StringComparison.OrdinalIgnoreCase));
        if (selected == null && device.Endpoint.StartsWith(@"\\?\ROOT#", StringComparison.OrdinalIgnoreCase))
            selected = UniqueScanner(candidates);
        return new(cfg.SmtStationPage, device.DeviceId, selected, device.Framing, false);
    }
}

internal sealed partial class StationSessionDialog : Form
{
    private readonly ScanStore? _store;
    private readonly StationInputs? _inputs;
    private readonly Settings? _mqtt;
    private bool _autoOpen;
    private readonly bool _production;
    private readonly SmtStationServer _server;
    private readonly StationScanList _scans;
    private readonly string _previewSource;
    private readonly CancellationTokenSource _stop = new();
    private readonly TextBox _barcode = new() { Dock = DockStyle.Fill, PlaceholderText = "點此，再掃描一筆測試條碼" };
    private readonly Label _status = new() { Dock = DockStyle.Fill, Text = "正在啟動本機預覽…" };
    private readonly Button _open = new() { Text = "開啟過站網頁", AutoSize = true, Enabled = false };
    private readonly Button _send = new() { Text = "傳送預覽", AutoSize = true, Enabled = false };
    private readonly Button _sample = new() { Text = "送出範例條碼", AutoSize = true, Enabled = false };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 350 };
    private Task? _worker;
    private bool _closing, _ended;
    private bool? _connected;
    private RawKeyboardWindow? _reader;

    internal StationSessionDialog(UsbStation? usb, ScanStore? store, bool autoOpen = true,
        StationInputs? inputs = null, Settings? mqtt = null)
    {
        _inputs = inputs;
        _mqtt = mqtt;
        bool production = _production = inputs?.Production ?? usb!.Production;
        string? selected = usb?.Endpoint;
        if (usb != null && (production || mqtt != null) && (store == null || selected == null ||
            !RawKeyboardWindow.ListKeyboards().Contains(selected, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidOperationException("USB 掃描器已變更，請重新開啟掃描與傳送設定確認設備。");
        _store = store;
        _autoOpen = autoOpen;
        _server = inputs != null ? new SmtStationServer(inputs, store!, mqtt?.Edge.TestMode) :
            production || mqtt != null ? new SmtStationServer(usb!, store!, mqtt?.Edge.TestMode) :
            new SmtStationServer(usb!.Url, usb.Id, selected != null, usb.Role);
        Text = (production ? "MES 正式過站 · " : "MES 預覽 · 不過站 · ") + (inputs?.Source ?? usb!.Id);
        if (mqtt != null) Text += $"  +  {(mqtt.Edge.IsManaged ? "SODA" : "MQTT")} {(mqtt.Edge.TestMode ? "測試" : "正式")}";
        _status.Text = "正在啟動本機連線…";
        Font = new Font("Microsoft JhengHei UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(237, 242, 243);
        ClientSize = new Size(980, 590);
        MinimumSize = new Size(820, inputs == null ? 540 : 502);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
            Padding = new Padding(14, 8, 14, 6) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 46, 34, inputs == null ? 38 : 0 }) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, inputs == null ? 100 : 44));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, inputs == null ? 0 : 56));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Font = new Font(Font, FontStyle.Bold);
        _status.AutoEllipsis = true;
        header.Controls.Add(_status, 0, 0);
        grid.Controls.Add(header, 0, 0);
        grid.Controls.Add(new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
            Text = production ? "請保持此視窗開啟。在網頁輸入工號按 Enter，看到「正式過站中」再掃碼。" :
                inputs == null && selected == null ? "輸入條碼後按 Enter 或「傳送預覽」。不寫入 MES。" :
                "MES 預覽不過站。請用掃描器測試，在網頁核對條碼與方向。" }, 0, 1);
        if (inputs == null) grid.Controls.Add(_barcode, 0, 2);
        else
        {
            var devices = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            header.Controls.Add(devices, 1, 0);
            void RefreshInputs() => devices.Text = string.Join("　", inputs.Config.ScannerProfiles.Select(p =>
                (p.Transport == "serial" ? p.Host : p.Host + ":" + p.Port) +
                (store!.StationConnected(p.DeviceId) ? " 已連線" : " 等待連線")));
            RefreshInputs();
            _timer.Tick += (_, _) => { if (!_closing) RefreshInputs(); };
        }
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        row.Controls.AddRange(new Control[] { _send, _sample, _open });
        header.Controls.Add(row, 2, 0);
        _scans = new StationScanList(mqtt, production);
        _previewSource = selected == null ? "手動輸入" : "USB " + usb!.Id;
        grid.Controls.Add(_scans, 0, 3);
        if (store != null)
        {
            int ticks = 0;
            Load += (_, _) => RefreshScans();
            _timer.Tick += (_, _) => { if (!_closing && ticks++ % 2 == 0) RefreshScans(); };
        }
        var delivery = new Label { Name = "DeliverySummary", Dock = DockStyle.Fill, ForeColor = Color.FromArgb(46, 70, 96), Text = production ?
            "MES 正式 · 過站結果以網頁為準，不傳送到 SODA。\n結束時請先在網頁暫停過站，再關閉此視窗。" :
            "僅供測試。不保留條碼、不發送 MQTT 或寫入 MES。\n關閉此視窗即可釋放 3010，回到主程式啟動收集。" };
        grid.Controls.Add(delivery, 0, 4);
        if (mqtt != null)
        {
            delivery.Text = "正在啟動 MQTT…";
            int ticks = 0;
            _timer.Tick += (_, _) =>
            {
                if (_closing || ticks++ % 6 != 0) return;
                var counts = store!.MqttCounts();
                var state = !mqtt.Edge.IsManaged ? "Broker" : MqttTransport.ManagedStatus.Phase switch
                {
                    "ready" => "SODA 已連線", "waiting_ack" => "等待 SODA 回執",
                    "retry" => "SODA 重連中", _ => "SODA 連線中"
                };
                delivery.Text = DeliverySummary(state, counts);
            };
        }
        Controls.Add(grid);
        _sample.Visible = inputs == null && !production && mqtt == null;
        _send.Visible = inputs == null && selected == null;
        _send.Click += (_, _) => ShowCode(_barcode.Text.Trim());
        _sample.Click += (_, _) => ShowCode("TEST-" + DateTime.Now.ToString("HHmmss"), "範例");
        _open.Click += (_, _) => LaunchPage();
        _timer.Tick += (_, _) => UpdateLink();
        if (usb != null && selected == null) AcceptButton = _send;
        else if (usb != null && selected != null)
        {
            _send.Visible = false;
            _barcode.ReadOnly = true;
            _barcode.PlaceholderText = "等待 2D BarCode Scanner 掃碼";
            var scanner = new HF811Collector.EdgeScannerProfile { Kind = "hid", Endpoint = selected,
                DeviceId = usb.Id, Framing = usb.Framing };
            _reader = new RawKeyboardWindow(new[] { scanner }, (source, code) =>
            {
                if (_closing || _stop.IsCancellationRequested || (mqtt == null && !_server.HasClient)) return;
                code = code.Trim();
                if (!production && mqtt == null) { ShowCode(code); return; }
                if (code.Length is 0 or > 100 || code.Any(char.IsControl))
                {
                    _status.Text = "條碼格式不符，未傳送。";
                    return;
                }
                try
                {
                    _store!.Save(System.Text.Encoding.UTF8.GetBytes(code), source.DeviceId, source.Endpoint);
                    _barcode.Text = code;
                    _status.Text = "已讀取 · 請在網頁核對過站結果 · " + DateTime.Now.ToString("HH:mm:ss");
                }
                catch (Exception ex)
                {
                    _status.Text = "儲存失敗，已停止連線。請核對 MES 後重新啟動。";
                    AppLog.WriteLine("[SMT] USB save failed: " + ex.GetType().Name);
                    _stop.Cancel();
                }
            });
        }
        Shown += StartSession;
        FormClosing += StopSession;
    }

    private static string DeliverySummary(string state, (long Pending, long Delivered) counts) =>
        $"{state} · 累計確認 {counts.Delivered} 筆，待確認 {counts.Pending} 筆\n" +
        "MQTT 在網頁未連線時仍會收碼。MES 過站結果請看網頁。";

    private void RefreshScans()
    {
        if (_store == null) return;
        try { _scans.RefreshFrom(_store, _server); }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            _status.Text = "清單讀取失敗，將自動重試。";
            _connected = null;
        }
    }

    private async void StartSession(object? sender, EventArgs e)
    {
        _worker = RunSessionAsync(_server, _inputs, _mqtt, _store, _stop.Token);
        _timer.Start();
        try { await _worker; }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) { _stop.Cancel(); _timer.Stop(); _status.Text = ex.Message; }
    }

    internal static async Task RunSessionAsync(SmtStationServer server, StationInputs? inputs, Settings? mqtt,
        ScanStore? store, CancellationToken stop, int port = SmtStationServer.Port)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop);
        // StationInputs or RawKeyboardWindow owns the scanner. MQTT consumes the same SQLite rows.
        var station = inputs?.RunAsync(server, store!, linked.Token, port) ?? server.RunAsync(linked.Token, port);
        if (mqtt == null) { await station; return; }
        var sender = MqttTransport.RunAsync(mqtt, store!, linked.Token);
        try { await Task.WhenAny(station, sender); }
        finally
        {
            linked.Cancel();
            await Task.WhenAll(station, sender);
        }
    }

    private void UpdateLink()
    {
        if (!_server.IsReady || _closing) return;
        var connected = _server.HasClient;
        if (_connected == connected) return;
        _connected = connected;
        _open.Enabled = !connected;
        _sample.Enabled = _send.Enabled = connected && _store == null;
        _status.Text = connected ? (_production ? "正式模式 · 網頁已連線" : "網頁已連線 · 僅預覽") : "請開啟過站網頁，等待連線完成。";
        if (connected && _inputs == null && !_production) _barcode.Focus();
        if (_autoOpen && !connected) LaunchPage();
        _autoOpen = false;
    }

    private void LaunchPage()
    {
        try { Process.Start(new ProcessStartInfo(_server.LaunchUrl) { UseShellExecute = true }); }
        catch { _status.Text = "無法啟動瀏覽器。"; }
    }

    private void ShowCode(string text, string? source = null)
    {
        if (!_server.Preview(text))
        {
            _status.Text = "請確認已連線，並輸入 1 至 100 字元的測試條碼。";
            return;
        }
        _status.Text = "已送往預覽頁面 · " + DateTime.Now.ToString("HH:mm:ss");
        _scans.Preview(text, source ?? _previewSource);
        _barcode.Text = _reader == null ? "" : text;
        _barcode.Focus();
    }

    private async void StopSession(object? sender, FormClosingEventArgs e)
    {
        if (_ended) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _reader?.Dispose();
        _timer.Dispose();
        _stop.Cancel();
        await Task.Yield();
        try { if (_worker != null) await _worker; }
        catch (Exception) { /* Reported by StartSession. */ }
        _stop.Dispose();
        _ended = true;
        Close();
    }
}
