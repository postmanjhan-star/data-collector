using System.Drawing;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private const int ScanDisplayLimit = 200;
    private TableLayoutPanel? _shell;
    private TableLayoutPanel? _scanLayout;
    private readonly Label _environmentBadge = MLabel("模式未設定", 10, true, Warning);
    private readonly Button _settingsMenuButton = MButton("設定 ▾", BlueModern, true);
    private readonly Button _backToScans = MButton("← 返回掃描清單", BlueModern, true);
    private readonly Button _quickTest = MButton("準備離線測試", BlueModern, true);
    private readonly TableLayoutPanel _simulatorTools = new()
    {
        Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
        GrowStyle = TableLayoutPanelGrowStyle.FixedSize, Margin = Padding.Empty,
        BackColor = Color.FromArgb(255, 245, 221)
    };
    private readonly Panel _testTools = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TableLayoutPanel _latestDevices = new()
    {
        Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1,
        GrowStyle = TableLayoutPanelGrowStyle.FixedSize, Margin = Padding.Empty
    };
    private readonly DataGridView _scanGrid = CreateScanGrid();

    internal static DataGridView CreateScanGrid()
    {
        var grid = new DataGridView
        {
            Name = "RecentScans", AccessibleName = "最近掃描條碼清單", Dock = DockStyle.Fill,
            ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, BorderStyle = BorderStyle.None,
            BackgroundColor = Color.White, AutoGenerateColumns = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            EnableHeadersVisualStyles = false, ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
            Margin = Padding.Empty
        };
        grid.DefaultCellStyle.Font = new Font("Microsoft JhengHei UI", 10);
        grid.DefaultCellStyle.ForeColor = InkModern;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(219, 239, 238);
        grid.DefaultCellStyle.SelectionForeColor = InkModern;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(247, 250, 250);
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(225, 235, 236);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = InkModern;
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold);
        grid.ColumnHeadersHeight = 34;
        grid.RowTemplate.Height = 31;
        foreach (var (name, text, weight, minimum) in new[]
        {
            ("Time", "時間", 15f, 148), ("Source", "來源", 20f, 130),
            ("Barcode", "條碼 Barcode", 39f, 170), ("Result", "掃描結果", 12f, 98),
            ("Delivery", "資料狀態", 27f, 180)
        })
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = name, HeaderText = text, FillWeight = weight, MinimumWidth = minimum,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
        grid.Columns["Barcode"]!.DefaultCellStyle.Font = new Font("Consolas", 11, FontStyle.Bold);
        return grid;
    }

    private readonly TextBox _barcodeSearch = new() { Dock = DockStyle.Fill, PlaceholderText = "搜尋條碼（最近 200 筆）", AccessibleName = "搜尋條碼" };
    private readonly ComboBox _scanSource = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "篩選掃描來源" };
    private readonly CheckBox _followScans = new() { Text = "跟隨最新", Checked = true, Dock = DockStyle.Fill, AutoSize = false, AccessibleName = "自動跟隨最新條碼" };
    private readonly Button _latestScansButton = MButton("回到最新", BlueModern, true);
    private readonly Label _scanScope = MLabel("收集後顯示條碼", 9, false, MutedModern);
    private readonly Label _scanTotals = MLabel("", 8.5f, false, MutedModern);
    private readonly TextBox _selectedBarcode = new()
    {
        Name = "FullBarcode", AccessibleName = "完整條碼", ReadOnly = true, Dock = DockStyle.Fill,
        Font = new Font("Consolas", 12, FontStyle.Bold), BackColor = Color.White,
        BorderStyle = BorderStyle.FixedSingle, WordWrap = false, ShortcutsEnabled = true
    };
    private readonly Label _selectedScanInfo = MLabel("選取一筆查看完整條碼；雙擊可開啟詳情。", 9, false, MutedModern);
    private readonly Button _copyBarcode = MButton("複製條碼", BlueModern, true);
    private readonly Dictionary<string, RecentScan> _latestByDevice = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Label Heading, TextBox Barcode)> _latestDeviceControls = new(StringComparer.Ordinal);
    private IReadOnlyList<ScannerProfile> _displayProfiles = Array.Empty<ScannerProfile>();
    private IReadOnlyList<RecentScan> _recentScans = Array.Empty<RecentScan>();
    private IReadOnlyList<RecentScan> _shownScans = Array.Empty<RecentScan>();
    private Settings? _scanSettingsSnapshot;
    private bool _renderingScans;
    private bool _updatingSourceFilter;
    private bool _scanDisplayError;

    private sealed record ScanSourceItem(string? DeviceId, string Caption)
    {
        public override string ToString() => Caption;
    }

    private Panel BuildScanOverview()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = BackColor };
        _scanLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7,
            GrowStyle = TableLayoutPanelGrowStyle.FixedSize, Margin = Padding.Empty
        };
        _scanLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _scanLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        _scanLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        _scanLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        _scanLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        _scanLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _scanLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        _scanLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        page.Controls.Add(_scanLayout);

        var tools = _simulatorTools;
        tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,
            Math.Max(150, TextRenderer.MeasureText(_quickTest.Text, _quickTest.Font).Width + 20)));
        tools.Controls.Add(MLabel("收集測試 · 僅測試收碼與傳送，MES 過站請看網頁", 9.5f, true, Warning), 0, 0);
        PrepareAction(_simulate, "模擬掃描", Color.White, InkModern);
        _simulate.Margin = new Padding(4);
        _simulate.Click += async (_, _) => await ToggleSimulatorAsync();
        _quickTest.Margin = new Padding(4);
        _quickTest.Click += (_, _) => PrepareOfflineTest();
        tools.Controls.Add(_simulate, 1, 0);
        tools.Controls.Add(_quickTest, 2, 0);
        _testTools.Controls.Add(tools);
        _testTools.Controls.Add(_stationInfo);
        _scanLayout.Controls.Add(_testTools, 0, 0);
        _latestDevices.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _scanLayout.Controls.Add(_latestDevices, 0, 1);

        var filter = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1,
            GrowStyle = TableLayoutPanelGrowStyle.FixedSize, Margin = new Padding(0, 4, 0, 2)
        };
        filter.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        filter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filter.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 205));
        filter.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 98));
        filter.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 102));
        _barcodeSearch.Margin = _scanSource.Margin = new Padding(2, 4, 7, 4);
        _barcodeSearch.TextChanged += (_, _) => RenderScanRows();
        _scanSource.SelectedIndexChanged += (_, _) => { if (!_updatingSourceFilter) RenderScanRows(); };
        _followScans.CheckedChanged += (_, _) =>
        {
            if (_followScans.Checked) { _shownScans = _recentScans; RenderScanRows(); UpdateLatestDevices(); }
            UpdateScanScope();
        };
        _latestScansButton.Click += (_, _) =>
        {
            _shownScans = _recentScans;
            _followScans.Checked = true;
            RenderScanRows();
            UpdateLatestDevices();
            if (_scanGrid.Rows.Count > 0) _scanGrid.FirstDisplayedScrollingRowIndex = 0;
        };
        filter.Controls.Add(_barcodeSearch, 0, 0);
        filter.Controls.Add(_scanSource, 1, 0);
        filter.Controls.Add(_followScans, 2, 0);
        filter.Controls.Add(_latestScansButton, 3, 0);
        _scanLayout.Controls.Add(filter, 0, 2);
        _scanScope.Name = "ScanScope";
        _scanLayout.Controls.Add(_scanScope, 0, 3);

        _scanGrid.CellMouseDown += (_, e) => { if (e.RowIndex >= 0) PauseScanDisplay(); };
        _scanGrid.MouseWheel += (_, _) => PauseScanDisplay();
        _scanGrid.Scroll += (_, e) => { if (!_renderingScans && e.ScrollOrientation == ScrollOrientation.VerticalScroll) PauseScanDisplay(); };
        _scanGrid.KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End) PauseScanDisplay();
        };
        _scanGrid.SelectionChanged += (_, _) => { if (!_renderingScans) ShowSelectedScan(); };
        _scanGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) ShowScanDetails(); };
        _scanLayout.Controls.Add(_scanGrid, 0, 4);

        var selected = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2,
            GrowStyle = TableLayoutPanelGrowStyle.FixedSize, Margin = new Padding(0, 6, 0, 0)
        };
        selected.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        selected.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
        selected.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        selected.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        selected.Controls.Add(_selectedBarcode, 0, 0);
        _selectedBarcode.Enter += (_, _) => PauseScanDisplay();
        _copyBarcode.Click += (_, _) => CopySelectedBarcode();
        selected.Controls.Add(_copyBarcode, 1, 0);
        selected.Controls.Add(_selectedScanInfo, 0, 1);
        selected.SetColumnSpan(_selectedScanInfo, 2);
        _scanLayout.Controls.Add(selected, 0, 5);
        _scanTotals.Name = "ScanTotals";
        _scanLayout.Controls.Add(_scanTotals, 0, 6);
        return page;
    }

    private void RefreshOperatorMode()
    {
        _scanHelp.ForeColor = MutedModern;
        var edge = _stationActive ? _activeEdgeConfig?.Edge : _edge;
        _scanHelp.Text = _stationActive || _stationServer != null
            ? "正式掃碼時請保持 MES 網頁在前景，過站結果以網頁為準。SODA 回執只確認收碼。"
            : edge?.IsManaged == true
                ? "線別與站點請在 SODA 綁定。SODA 已確認只代表收碼，扣料結果請查後端。"
                : "請在「設定 → 掃描與傳送設定」選擇設備和傳送目的地。";
        bool test = !_stationActive && edge?.TestMode == true;
        _environmentBadge.Text = edge == null ? (_stationActive ? _stationProduction ? "MES 正式" : "MES 預覽" : "模式未設定") :
            (edge.IsManaged ? "SODA" : edge.MqttEnabled ? "MQTT" : "收集") + (edge.TestMode ? " 測試" : " 正式");
        _environmentBadge.ForeColor = edge?.TestMode == true || (edge == null && !_stationProduction) ? Warning : BlueModern;
        _stationInfo.Visible = _stationActive;
        _simulatorTools.Visible = test;
        _testTools.Visible = test || _stationActive;
        // Match the fixed header and filter rows. At 144 DPI keep three complete scans in 820 × 600.
        if (_scanLayout != null) _scanLayout.RowStyles[0].Height = test || _stationActive
            ? Math.Max(46, _quickTest.Font.Height + 18) : 0;
        _simulate.Visible = _quickTest.Visible = test;
        _quickTest.Enabled = test && CanConfigureEdge;
        UpdateScanScope();
    }

    private void UpdateScanSources(IReadOnlyList<ScannerProfile> profiles)
    {
        // ScannerProfile workers trim IDs; legacy Edge inputs preserve their configured ID.
        // Project display-only identities without mutating the user's device configuration.
        _displayProfiles = profiles.Select(p => new ScannerProfile
        {
            DeviceId = _edge?.Devices.Any(d => d.DeviceId == p.DeviceId) == true ? p.DeviceId : p.DeviceId.Trim(),
            Role = p.Role, Transport = p.Transport, Host = p.Host, Port = p.Port, Framing = p.Framing,
            BaudRate = p.BaudRate
        }).ToArray();
        RefreshScanSourceFilter();
        var featured = _displayProfiles.OrderBy(p => p.Role == "top" ? 0 : p.Role == "bottom" ? 1 : 2).Take(2).ToArray();
        string[] identities = featured.Select(p => p.DeviceId).ToArray();
        if (!_latestDeviceControls.Keys.SequenceEqual(identities))
        {
            _latestDevices.SuspendLayout();
            foreach (Control child in _latestDevices.Controls.Cast<Control>().ToArray()) child.Dispose();
            _latestDevices.Controls.Clear();
            _latestDevices.ColumnStyles.Clear();
            _latestDeviceControls.Clear();
            _latestDevices.ColumnCount = Math.Max(1, featured.Length);
            foreach (var profile in featured)
            {
                _latestDevices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / featured.Length));
                var card = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1,
                    GrowStyle = TableLayoutPanelGrowStyle.FixedSize, BackColor = Color.White,
                    Padding = new Padding(9, 2, 9, 2), Margin = new Padding(0, 2, 6, 4)
                };
                card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                card.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
                card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                var heading = MLabel("", 8.5f, true, MutedModern);
                heading.UseMnemonic = false;
                var code = new TextBox { ReadOnly = true, TabStop = false, BorderStyle = BorderStyle.None, BackColor = Color.White, Dock = DockStyle.Fill, Font = new Font("Consolas", 12, FontStyle.Bold), AccessibleName = "設備最新完整條碼" };
                code.Enter += (_, _) => PauseScanDisplay();
                card.Controls.Add(heading, 0, 0);
                card.Controls.Add(code, 0, 1);
                _latestDevices.Controls.Add(card);
                _latestDeviceControls[profile.DeviceId] = (heading, code);
            }
            _latestDevices.ResumeLayout(true);
        }
        if (_followScans.Checked) UpdateLatestDevices();
    }

    private string ScanSourceCaption(string deviceId)
    {
        var profile = _displayProfiles.FirstOrDefault(p => p.DeviceId == deviceId);
        if (profile == null) return deviceId;
        var station = _stationProfiles?.FirstOrDefault(p => p.DeviceId.Trim() == deviceId);
        string label = station?.Transport switch
        {
            "serial" => station.Host,
            "tcp-connect" or "tcp-listen" => $"{station.Host}:{station.Port}",
            _ => deviceId
        };
        return $"{RoleLabel(profile.Role)} · {label}";
    }

    private void RefreshScanSourceFilter()
    {
        string? selected = (_scanSource.SelectedItem as ScanSourceItem)?.DeviceId;
        var sources = new[] { new ScanSourceItem(null, "全部來源") }
            .Concat(_displayProfiles.Select(p => p.DeviceId).Concat(_recentScans.Select(s => s.DeviceId)).Concat(_shownScans.Select(s => s.DeviceId))
                .Distinct(StringComparer.Ordinal).Select(id => new ScanSourceItem(id, ScanSourceCaption(id))))
            .ToArray();
        if (_scanSource.Items.Cast<ScanSourceItem>().SequenceEqual(sources)) return;
        _updatingSourceFilter = true;
        try
        {
            _scanSource.Items.Clear();
            _scanSource.Items.AddRange(sources);
            _scanSource.SelectedIndex = Math.Max(0, Array.FindIndex(sources, s => s.DeviceId == selected));
        }
        finally { _updatingSourceFilter = false; }
    }

    private void BeginScanFeed(Settings settings)
    {
        ResetScanFeed();
        // A previous scanner or barcode filter can hide every scan on a new shift.
        _barcodeSearch.Clear();
        if (_scanSource.Items.Count != 0) _scanSource.SelectedIndex = 0;
        _scanSettingsSnapshot = settings;
        if (_store is null) return;
        // Seed at most two low-frequency devices once, never rescan their history on each timer tick.
        foreach (string deviceId in _latestDeviceControls.Keys)
            if (_store.RecentScans(1, deviceId).FirstOrDefault() is { } scan && MatchesCurrentStation(scan)) _latestByDevice[deviceId] = scan;
        RefreshScanFeed();
    }

    private bool MatchesCurrentStation(RecentScan scan) =>
        !_stationActive || _stationServer?.ScanSource(scan) != null;

    private void RefreshScanFeed()
    {
        if (_store is null) return;
        ShowSerialStatus();
        _recentScans = _store.RecentScans(ScanDisplayLimit).Where(MatchesCurrentStation).ToArray();
        _scanDisplayError = false;
        foreach (var group in _recentScans.Where(s => _latestDeviceControls.ContainsKey(s.DeviceId)).GroupBy(s => s.DeviceId))
            _latestByDevice[group.Key] = group.First();
        RefreshScanSourceFilter();
        if (_followScans.Checked)
        {
            bool changed = !_shownScans.SequenceEqual(_recentScans);
            _shownScans = _recentScans;
            if (changed) RenderScanRows();
            UpdateLatestDevices();
        }
        UpdateScanScope();
        if (_stationActive)
        {
            _scanTotals.Text = _activeEdgeConfig != null
                ? $"{_overviewSyncDetail.Text}　|　{_overviewSync.Text}"
                : _stationProduction ? $"本機掃碼 {_total.Text} 筆　·　重複 {_duplicates.Text}　·　讀取失敗 {_noReads.Text}"
                    : "僅預覽，關閉後不保留條碼。";
            return;
        }
        _scanTotals.Text = $"本機資料庫：共 {_total.Text} 筆 · 有效 {_accepted.Text} · 重複 {_duplicates.Text} · 讀取失敗 {_noReads.Text}　 |　{_overviewSync.Text}";
    }

    private void ShowSerialStatus()
    {
        if (_store == null || _stopping || _collectorCts == null) return;
        var ports = _displayProfiles.Where(p => p.Transport == "serial")
            .Select(p => (Profile: p, Status: _store.SerialInput(p.DeviceId)))
            .OrderByDescending(row => row.Status?.Issue != null).ToArray();
        if (ports.Length == 0) return;
        _scanHelp.ForeColor = ports[0].Status?.Issue == null ? MutedModern : Warning;
        _scanHelp.Text = string.Join("　｜　", ports.Take(2).Select(row =>
            $"{row.Profile.Host} {row.Profile.BaudRate} {row.Profile.Framing.ToUpperInvariant()} · " +
            (row.Status is null ? "連線中" : $"{row.Status.Bytes} B" +
             (row.Status.Issue == null ? row.Status.Bytes == 0 ? " 等待資料" : "" : $" {row.Status.Issue}"))))
            + (ports.Length > 2 ? "　更多請看設備狀態與統計" : "");
    }

    private void UpdateLatestDevices()
    {
        foreach (var (id, controls) in _latestDeviceControls)
        {
            string prefix = ScanSourceCaption(id);
            if (_latestByDevice.TryGetValue(id, out var latest))
            {
                controls.Heading.Text = $"{prefix}　{LocalScanTime(latest)} · {ScanResultLabel(latest)}";
                controls.Barcode.Text = latest.IsNoRead ? "未讀到條碼（NOREAD）" : latest.Barcode;
                controls.Barcode.ForeColor = latest.IsNoRead || latest.IsDuplicate ? Warning : InkModern;
            }
            else
            {
                controls.Heading.Text = prefix;
                controls.Barcode.Text = "尚無掃描紀錄";
                controls.Barcode.ForeColor = MutedModern;
            }
        }
    }

    private void ResetScanFeed()
    {
        _recentScans = _shownScans = Array.Empty<RecentScan>();
        _scanSettingsSnapshot = null;
        if (!_stationActive && _stationProfiles != null)
        {
            _stationProfiles = null;
            _stationProduction = false;
            UpdateConnectionLine();
        }
        _latestByDevice.Clear();
        _scanDisplayError = false;
        _followScans.Checked = true;
        _scanTotals.Text = "";
        RefreshScanSourceFilter();
        RenderScanRows();
        UpdateLatestDevices();
    }

    private void PauseScanDisplay()
    {
        if (!_renderingScans) _followScans.Checked = false;
    }

    private void UpdateScanScope()
    {
        int newCount = _recentScans.Count(s => s.Id > (_shownScans.FirstOrDefault()?.Id ?? 0));
        string activity = _scanDisplayError ? "查詢失敗，顯示上次快照" : _collectorCts is null
            ? _recentScans.Count == 0 ? "尚無掃描紀錄" : "已暫停，保留最後畫面" : "收集中";
        string count = newCount == ScanDisplayLimit ? $"至少 {newCount}" : newCount.ToString();
        string view = _followScans.Checked ? "最新在上" : $"畫面已暫停 · 新增 {count} 筆";
        string who = !_stationActive && _store?.OperatorId is { } id ? $"工號 {id}　|　" : "";
        _scanScope.Text = $"{who}{activity}　|　{view}　|　最近 {ScanDisplayLimit} 筆範圍，顯示 {_scanGrid.Rows.Count} 筆";
        _scanScope.ForeColor = _scanDisplayError || !_followScans.Checked ? Warning : MutedModern;
    }

    internal static string LocalScanTime(RecentScan scan) => DateTimeOffset.TryParse(scan.ReceivedAtUtc, out var at)
        ? at.ToLocalTime().ToString("HH:mm:ss.fff") : scan.ReceivedAtUtc;

    internal static string ScanResultLabel(RecentScan scan) => scan.IsNoRead ? "讀取失敗" : scan.IsDuplicate ? "重複" : "已讀取";

    internal static string ScanDeliveryLabel(RecentScan scan, Settings? settings)
    {
        if (settings is { UsesEdge: true } && settings.Edge.MqttEnabled)
        {
            if (settings.Edge.IsManaged && scan.NasRequired)
                return "已存本機 · " + (scan.MqttDelivered ? "SODA 已收" : "SODA 待確認") + " · " +
                    (scan.NasDelivered ? "NAS 已收" : "NAS 待確認");
            return scan.MqttDelivered
                ? settings.Edge.IsManaged ? "已存本機 · SODA 已確認" : "已存本機 · Broker 已收"
                : "已存本機 · 待確認";
        }
        if (scan.NasRequired)
            return "已存本機 · " + (scan.MqttDelivered ? "SODA 已有回執" : "SODA 待確認") + " · " +
                (scan.NasDelivered ? "NAS 已有回執" : "NAS 待確認（同步停用）");
        if (settings?.SyncEnabled == true)
            return scan.SyncStatus switch
            {
                "synced" => "已存本機 · 伺服器已確認",
                "rejected" => "已存本機 · 伺服器拒收",
                _ => string.IsNullOrWhiteSpace(scan.LastSyncError) ? "已存本機 · 待同步" : "已存本機 · 待重試"
            };
        if (scan.SyncStatus == "synced") return "已存本機 · 已有伺服器回執";
        if (scan.SyncStatus == "rejected") return "已存本機 · 曾被伺服器拒收";
        if (scan.MqttDelivered) return "已存本機 · 已有傳送回執";
        return "已存本機 · 未啟用同步";
    }

    private string DeliveryText(RecentScan scan)
    {
        if (_stationProfiles == null) return ScanDeliveryLabel(scan, _scanSettingsSnapshot);
        if (_scanSettingsSnapshot?.Edge.MqttEnabled != true) return _stationProduction ? "已存本機" : "僅預覽";
        return ScanDeliveryLabel(scan, _scanSettingsSnapshot).Replace("已存本機 · ", "");
    }

    private void RenderScanRows()
    {
        if (_scanGrid.Columns.Count == 0) return;
        long? selectedId = (_scanGrid.CurrentRow?.Tag as RecentScan)?.Id;
        string? source = (_scanSource.SelectedItem as ScanSourceItem)?.DeviceId;
        string query = _barcodeSearch.Text.Trim();
        var rows = _shownScans.Where(s => (source is null || s.DeviceId == source) &&
            (query.Length == 0 || s.Barcode.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        _renderingScans = true;
        _scanGrid.SuspendLayout();
        try
        {
            _scanGrid.Rows.Clear();
            foreach (var scan in rows)
            {
                int index = _scanGrid.Rows.Add(LocalScanTime(scan), ScanSourceCaption(scan.DeviceId),
                    scan.IsNoRead ? "—（未讀到條碼）" : scan.Barcode, ScanResultLabel(scan), DeliveryText(scan));
                var row = _scanGrid.Rows[index];
                row.Tag = scan;
                row.Cells["Barcode"].ToolTipText = scan.IsNoRead ? "設備回傳：" + scan.Barcode : scan.Barcode;
                row.Cells["Source"].ToolTipText = ScanSourceCaption(scan.DeviceId) + "\n" + scan.SourceAddress;
                row.Cells["Time"].ToolTipText = scan.ReceivedAtUtc;
                row.Cells["Delivery"].ToolTipText = scan.LastSyncError ?? (scan.MqttDelivered ? "傳送確認不代表完成過站或扣料。" : "原始事件已儲存在本機資料庫。\n事件 ID：" + scan.EventId);
                if (scan.IsDuplicate || scan.IsNoRead) row.Cells["Result"].Style.ForeColor = Warning;
                if (scan.SyncStatus == "rejected") row.Cells["Delivery"].Style.ForeColor = Warning;
            }
            if (rows.Length > 0)
            {
                int selected = _followScans.Checked ? 0 : Array.FindIndex(rows, s => s.Id == selectedId);
                _scanGrid.CurrentCell = _scanGrid.Rows[Math.Max(0, selected)].Cells["Barcode"];
                if (_scanGrid.DisplayedRowCount(true) > 0) _scanGrid.FirstDisplayedScrollingRowIndex = 0;
            }
        }
        finally { _scanGrid.ResumeLayout(); _renderingScans = false; }
        ShowSelectedScan();
        UpdateScanScope();
    }

    private void ShowSelectedScan()
    {
        var scan = _scanGrid.CurrentRow?.Tag as RecentScan;
        _selectedBarcode.Text = scan is { IsNoRead: false } ? scan.Barcode : "";
        _copyBarcode.Enabled = scan is { IsNoRead: false };
        _selectedScanInfo.Text = scan is null
            ? "選取一筆查看完整條碼；雙擊可開啟詳情。"
            : $"{ScanSourceCaption(scan.DeviceId)} · {LocalScanTime(scan)} · {ScanResultLabel(scan)} · {DeliveryText(scan)}";
        _selectedScanInfo.UseMnemonic = false;
    }

    private void CopySelectedBarcode()
    {
        if (_scanGrid.CurrentRow?.Tag is not RecentScan { IsNoRead: false } scan) return;
        try { Clipboard.SetText(scan.Barcode); }
        catch (System.Runtime.InteropServices.ExternalException ex) { ReportError("無法複製條碼", ex); }
    }

    private void ShowScanDetails()
    {
        if (_scanGrid.CurrentRow?.Tag is not RecentScan scan) return;
        PauseScanDisplay();
        using var dialog = new Form { Text = "掃描詳情", StartPosition = FormStartPosition.CenterParent, Size = new Size(700, 380), MinimumSize = new Size(480, 300), Font = Font };
        var detail = new TextBox { ReadOnly = true, Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 11), BackColor = Color.White };
        detail.Text = string.Join(Environment.NewLine, new[]
        {
            scan.IsNoRead ? "讀取失敗；設備原始回傳：" + scan.Barcode : "完整條碼：" + scan.Barcode,
            "來源：" + ScanSourceCaption(scan.DeviceId), "端點：" + scan.SourceAddress,
            "接收時間（UTC）：" + scan.ReceivedAtUtc, "掃描結果：" + ScanResultLabel(scan),
            "資料狀態：" + DeliveryText(scan), "事件 ID：" + scan.EventId,
            "同步訊息：" + (scan.LastSyncError ?? "—"),
            "掃描與傳送確認不代表完成過站或扣料。"
        });
        dialog.Controls.Add(detail);
        dialog.ShowDialog(this);
    }
}
