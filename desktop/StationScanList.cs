using HF811Collector;

namespace HF811Collector.Desktop;

// This view never opens a scanner or consumes the browser's WebSocket stream.
internal sealed class StationScanList : TableLayoutPanel
{
    private const int Limit = 200;
    private readonly DataGridView _rows = MainForm.CreateScanGrid();
    private readonly TextBox _search = new() { Name = "ScanSearch", Dock = DockStyle.Fill, PlaceholderText = "搜尋條碼（最近 200 筆）" };
    private readonly Label _scope = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.Teal };
    private readonly CheckBox _follow = new() { Text = "跟隨最新", Name = "FollowLatest", AutoSize = true, Checked = true, Anchor = AnchorStyles.Left };
    private readonly TextBox _full = new() { Name = "FullBarcode", ReadOnly = true, BackColor = Color.White, Dock = DockStyle.Fill,
        PlaceholderText = "等待掃描", Font = new Font("Consolas", 12, FontStyle.Bold) };
    private readonly Button _copy = new() { Text = "複製條碼", AutoSize = true, Enabled = false };
    private readonly Settings? _mqtt;
    private readonly bool _production;
    private sealed record Entry(RecentScan Scan, string Source);
    private IReadOnlyList<Entry> _latest = Array.Empty<Entry>(), _shown = Array.Empty<Entry>();
    private bool _rendering;
    private long _previewId;

    internal StationScanList(Settings? mqtt, bool production)
    {
        _mqtt = mqtt;
        _production = production;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        ColumnCount = 1;
        RowCount = 3;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var latest = new Button { Name = "BackToLatest", Text = "回到最新", AutoSize = true };
        var searchLabel = new Label { Text = "搜尋條碼", Anchor = AnchorStyles.Left, AutoSize = true };
        Controls.Add(Bar(_scope, searchLabel, _search, _follow, latest), 0, 0);
        Controls.Add(_rows, 0, 1);
        Controls.Add(Bar(_full, _copy), 0, 2);
        _rows.Columns["Time"]!.MinimumWidth = TextRenderer.MeasureText("00:00:00.000", _rows.DefaultCellStyle.Font).Width + 8;
        _rows.Columns["Result"]!.MinimumWidth = TextRenderer.MeasureText("讀取失敗", _rows.DefaultCellStyle.Font).Width + 12;
        _rows.Columns["Delivery"]!.MinimumWidth = mqtt?.Edge.RequireNasReceipt == true ? 200 : 144;
        _rows.Columns["Delivery"]!.HeaderText = mqtt == null ? "紀錄" : mqtt.Edge.IsManaged ? "SODA 收件" : "MQTT 收件";
        _search.TextChanged += (_, _) => Render();
        _follow.CheckedChanged += (_, _) =>
        {
            if (_follow.Checked) { _shown = _latest; Render(); }
            else UpdateScope();
        };
        latest.Click += (_, _) => { _search.Clear(); _follow.Checked = true; };
        _rows.CellMouseDown += (_, e) => { if (e.RowIndex >= 0) _follow.Checked = false; };
        _rows.Scroll += (_, e) => { if (!_rendering && e.ScrollOrientation == ScrollOrientation.VerticalScroll) _follow.Checked = false; };
        _rows.KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End)
                _follow.Checked = false;
        };
        _rows.SelectionChanged += (_, _) => { if (!_rendering) ShowSelection(); };
        _full.Enter += (_, _) => _follow.Checked = false;
        _copy.Click += (_, _) =>
        {
            try { if (_full.TextLength > 0) Clipboard.SetText(_full.Text); }
            catch (System.Runtime.InteropServices.ExternalException) { _scope.Text = "剪貼簿忙碌，請重試"; }
        };
        UpdateScope();
    }

    private static TableLayoutPanel Bar(params Control[] controls)
    {
        var bar = new TableLayoutPanel { ColumnCount = controls.Length, RowCount = 1, Dock = DockStyle.Fill,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 4, 0, 4) };
        for (int i = 0; i < controls.Length; i++)
        {
            bar.ColumnStyles.Add(i == 0 || controls[i].Name == "ScanSearch"
                ? new ColumnStyle(SizeType.Percent, i == 0 ? 55 : 45) : new ColumnStyle(SizeType.AutoSize));
            bar.Controls.Add(controls[i], i, 0);
        }
        return bar;
    }

    internal void RefreshFrom(ScanStore store, SmtStationServer server)
    {
        var snapshot = store.RecentScans(Limit);
        var rows = new List<Entry>(snapshot.Count);
        foreach (var scan in snapshot)
            if (server.ScanSource(scan) is { } source) rows.Add(new Entry(scan, source));
        SetRows(rows);
    }

    // Manual and USB preview have no SQLite store. Keep only the current window's samples.
    internal void Preview(string code, string source)
    {
        var scan = new RecentScan(++_previewId, "", DateTimeOffset.UtcNow.ToString("O"), source, code, "",
            false, code == "NOREAD", "", null, false, null);
        SetRows(_latest.Prepend(new Entry(scan, source)).Take(Limit).ToArray());
    }

    private void SetRows(IReadOnlyList<Entry> rows)
    {
        _latest = rows;
        if (_follow.Checked && !_shown.SequenceEqual(rows)) { _shown = rows; Render(); }
        else UpdateScope();
    }

    private void UpdateScope()
    {
        var count = _latest.Count(x => x.Scan.Id > (_shown.FirstOrDefault()?.Scan.Id ?? 0));
        _scope.Text = _follow.Checked ? $"掃描清單  ·  {_rows.RowCount} 筆" : $"暫停跟隨  ·  新增 {count} 筆";
        _scope.ForeColor = _follow.Checked ? Color.Teal : Color.DarkOrange;
    }

    private void Render()
    {
        _rendering = true;
        _rows.SuspendLayout();
        try
        {
            _rows.Rows.Clear();
            string query = _search.Text.Trim();
            foreach (var (scan, source) in _shown)
            {
                if (!scan.Barcode.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                string state = _mqtt == null ? (_production ? "已存本機" : "僅預覽") :
                    scan.MqttDelivered ? (_mqtt.Edge.IsManaged ? "已確認" : "Broker 已收") : "待確認";
                if (scan.NasRequired) state += scan.NasDelivered ? " · NAS 已收" : " · NAS 待確認";
                int index = _rows.Rows.Add(MainForm.LocalScanTime(scan), source, scan.IsNoRead ? "—" : scan.Barcode,
                    MainForm.ScanResultLabel(scan), state);
                var row = _rows.Rows[index];
                row.Tag = scan;
                row.Cells["Time"].ToolTipText = scan.ReceivedAtUtc;
                row.Cells["Source"].ToolTipText = scan.DeviceId + " · " + source;
                if (scan.IsDuplicate || scan.IsNoRead) row.Cells["Result"].Style.ForeColor = Color.Firebrick;
                if (_mqtt != null) row.Cells["Delivery"].Style.ForeColor = scan.MqttDelivered ? Color.Teal : Color.DarkGoldenrod;
            }
            if (_rows.RowCount != 0) _rows.CurrentCell = _rows.Rows[0].Cells["Barcode"];
        }
        finally { _rows.ResumeLayout(); _rendering = false; }
        ShowSelection();
        UpdateScope();
    }

    private void ShowSelection()
    {
        _full.Text = _rows.CurrentRow?.Tag is RecentScan { IsNoRead: false } scan ? scan.Barcode : "";
        _copy.Enabled = _full.TextLength > 0;
        _full.PlaceholderText = _rows.RowCount == 0 ? (_search.TextLength == 0 ? "等待掃描" : "查無條碼") : "未讀取條碼";
    }
}
