using HF811Collector;

namespace HF811Collector.Desktop;

// A private in-memory store and the same serial workers as a real station.
// No browser, broker, outbox, configuration writes or retained barcode values.
internal sealed class SerialCheckDialog : Form
{
    internal SerialCheckDialog(Settings settings)
    {
        var profiles = settings.ScannerProfiles;
        if (profiles.Count == 0 || profiles.Any(p => p.Transport != "serial"))
            throw new ArgumentException("請先勾選要試掃的 COM 埠。");
        Text = "COM 離線試掃 · 不傳 MES 或 SODA";
        Font = new Font("Microsoft JhengHei UI", 10);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(780, 340);
        MinimumSize = new Size(580, 300);
        Padding = new Padding(14);
        var hint = new Label { Dock = DockStyle.Top, Height = 62, ForeColor = Color.Teal,
            Text = "請逐支掃描測試條碼，觀察哪個埠的接收量和筆數增加。\r\n若已收資料但沒有分筆，請核對結尾。無換行的掃描器可改用 IDLE 再試。" };
        var status = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Vertical, BackColor = Color.White, Text = "正在開啟 COM 埠…" };
        var close = new Button { Text = "結束試掃，返回設定", Dock = DockStyle.Bottom, Height = 42 };
        close.Click += (_, _) => Close();
        Controls.Add(status);
        Controls.Add(hint);
        Controls.Add(close);
        CancelButton = close;
        Shown += async (_, _) =>
        {
            using var store = ScanStore.Preview(1500);
            using var stop = new CancellationTokenSource();
            using var timer = new System.Windows.Forms.Timer { Interval = 200 };
            bool running = true;
            FormClosing += (_, e) =>
            {
                if (!running) return;
                e.Cancel = true;
                close.Enabled = false;
                stop.Cancel();
            };
            timer.Tick += (_, _) =>
            {
                string text = Describe(profiles, store);
                if (status.Text != text) status.Text = text;
            };
            timer.Start();
            try { await ScannerProfilesRunner.RunAsync(settings, store, stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "離線試掃中斷"); }
            finally
            {
                timer.Stop();
                running = false;
                if (!IsDisposed) Close();
            }
        };
    }

    internal static string Describe(IReadOnlyList<ScannerProfile> profiles, ScanStore store)
    {
        var counts = store.DeviceSnapshots().ToDictionary(s => s.DeviceId, s => s.Total);
        return string.Join("\r\n\r\n", profiles.Select(p =>
        {
            var info = store.SerialInput(p.DeviceId);
            string state = info == null ? "連線中" : info.Issue ?? (info.Bytes == 0 ? "已開啟，等待資料" : "");
            return $"{p.Host}　{p.BaudRate} {p.Framing.ToUpperInvariant()}　{info?.Bytes ?? 0} B　" +
                $"{counts.GetValueOrDefault(p.DeviceId)} 筆　{state}";
        }));
    }
}
