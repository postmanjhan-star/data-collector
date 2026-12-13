using System.Drawing;
using System.Windows.Forms;

namespace HF811Collector.Desktop;

// Dedicated visual tree: the existing Collector/SQLite lifecycle remains in MainForm.cs.
internal sealed partial class MainForm
{
    private readonly Panel _pageHost = new() { Dock = DockStyle.Fill };
    private readonly Label _connectionLine = new() { AutoSize = false, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(46, 70, 96) };
    private readonly Label _networkNote = new() { AutoSize = false, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(105, 121, 140) };
    private readonly TextBox _overviewLog = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, TabStop = false,
        BackColor = Color.White, ForeColor = Color.FromArgb(63, 80, 103),
        Font = new Font("Consolas", 9.25f)
    };
    private readonly Button _overviewTab = NavButton("概覽");
    private readonly Button _settingsTab = NavButton("設備設定");
    private readonly Button _logsTab = NavButton("運作日誌");
    private Panel? _overviewPage;
    private Panel? _settingsPage;
    private Panel? _logsPage;

    private static readonly Color InkModern = Color.FromArgb(30, 43, 49);
    private static readonly Color MutedModern = Color.FromArgb(74, 91, 98);
    private static readonly Color BlueModern = Color.FromArgb(13, 105, 108);
    private static readonly Color BorderModern = Color.FromArgb(211, 222, 223);
    private static readonly Color PanelModern = Color.White;

    private void BuildModernLayout()
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(820, 600);
        Size = new Size(1100, 740);
        BackColor = Color.FromArgb(237, 242, 243);

        SuspendLayout();
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
            BackColor = BackColor, Padding = new Padding(18, 10, 18, 8)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        Controls.Add(root);

        // Stable grid-based header instead of wrapping FlowLayout: no more overlap or clipped subtitle.
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 194));
        var iconBox = new PictureBox
        {
            Image = (Icon ?? SystemIcons.Application).ToBitmap(), Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(2, 10, 17, 13)
        };
        header.Controls.Add(iconBox, 0, 0);
        var titles = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, Margin = Padding.Empty };
        titles.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        titles.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var title = MLabel("SMT Data Collector", 20, true, InkModern);
        title.Name = "AppHeading";
        title.AutoSize = true;
        title.Margin = new Padding(0, 5, 0, 4);
        var subtitle = MLabel("原始掃描採集 / SQLite / HTTP 或 MQTT", 9.5f, false, MutedModern);
        subtitle.Name = "AppSubtitle";
        subtitle.AutoSize = true;
        subtitle.Margin = new Padding(0, 0, 0, 8);
        titles.Controls.Add(title, 0, 0);
        titles.Controls.Add(subtitle, 0, 1);
        header.Controls.Add(titles, 1, 0);
        _status.AutoSize = false;
        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleRight;
        _status.Font = new Font("Microsoft JhengHei UI", 11.5f, FontStyle.Bold);
        header.Controls.Add(_status, 2, 0);
        root.Controls.Add(header, 0, 0);

        var actions = new TableLayoutPanel { Name = "CollectorActions", Dock = DockStyle.Fill, ColumnCount = 4, Margin = new Padding(0, 4, 0, 9) };
        // Proportional command widths prevent the final command from consuming half the window.
        foreach (float width in new[] { 28f, 17f, 27f, 28f })
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        PrepareAction(_start, "▶  啟動收集", BlueModern);
        PrepareAction(_stop, "■  停止", Color.FromArgb(72, 91, 115));
        PrepareAction(_simulate, "模擬掃描", Color.White, InkModern);
        _start.Click += (_, _) => StartCollector();
        _stop.Click += async (_, _) => await StopCollectorAsync();
        _simulate.Click += async (_, _) => await ToggleSimulatorAsync();
        actions.Controls.Add(_start, 0, 0);
        actions.Controls.Add(_stop, 1, 0);
        actions.Controls.Add(_simulate, 2, 0);
        var quickTest = MButton("準備離線測試", BlueModern, true);
        quickTest.AccessibleName = "準備獨立離線測試";
        quickTest.Click += (_, _) => PrepareOfflineTest();
        actions.Controls.Add(quickTest, 3, 0);
        root.Controls.Add(actions, 0, 1);

        var nav = new TableLayoutPanel
        {
            Name = "CollectorNav", Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1,
            Padding = new Padding(0, 3, 0, 2),
            Margin = Padding.Empty, BackColor = BackColor
        };
        _overviewTab.Click += (_, _) => SwitchPage(0);
        _settingsTab.Click += (_, _) => SwitchPage(1);
        _logsTab.Click += (_, _) => SwitchPage(2);
        _syncTab.Click += (_, _) => SwitchPage(3);
        var updates = NavButton("軟體更新");
        updates.Name = "UpdateCenterAction";
        updates.FlatAppearance.BorderSize = 1;
        updates.FlatAppearance.BorderColor = BlueModern;
        updates.ForeColor = BlueModern;
        updates.Click += (_, _) => ShowUpdateCenter();
        foreach (Button button in new[] { _overviewTab, _settingsTab, _logsTab, _syncTab, updates })
        {
            nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
            button.Dock = DockStyle.Fill;
            nav.Controls.Add(button);
        }
        root.Controls.Add(nav, 0, 2);

        _pageHost.Margin = new Padding(0, 6, 0, 4);
        _overviewPage = BuildOverview();
        _settingsPage = BuildSettings();
        _logsPage = BuildLogs();
        _syncPage = BuildSyncPage();
        _pageHost.Controls.Add(_overviewPage);
        _pageHost.Controls.Add(_settingsPage);
        _pageHost.Controls.Add(_logsPage);
        _pageHost.Controls.Add(_syncPage);
        root.Controls.Add(_pageHost, 0, 3);
        SwitchPage(0);

        var footer = MLabel("系統匣常駐 · 關閉視窗不會停止掃碼 · 設定修改需重新啟動 Collector 才會生效", 9, false, MutedModern);
        footer.Dock = DockStyle.Fill;
        root.Controls.Add(footer, 0, 4);
        ResumeLayout(true);
    }

    private Panel BuildOverview()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = BackColor, AutoScroll = true };
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, Height = 490, ColumnCount = 1, RowCount = 3 };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 160));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 134));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(grid);
        // Top-docked content can scroll vertically rather than compressing nested labels.
        int minimumOverviewHeight = grid.Height;
        page.Resize += (_, _) => grid.Height = Math.Max(LogicalToDeviceUnits(minimumOverviewHeight), page.ClientSize.Height);

        var connectionCard = MCard();
        connectionCard.Margin = new Padding(0, 0, 0, 12);
        var connection = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
        connection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        connection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        connection.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        connection.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        connection.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var monitor = MLink("掃描設備與收碼統計  →");
        monitor.Name = "DeviceMonitorAction";
        monitor.Margin = Padding.Empty;
        monitor.TextAlign = ContentAlignment.MiddleLeft;
        monitor.Font = new Font("Microsoft JhengHei UI", 10, FontStyle.Bold);
        monitor.Click += (_, _) => ShowDeviceMonitor();
        connection.Controls.Add(monitor, 0, 0);
        connection.Controls.Add(MLabel("資料同步 / 伺服器回執", 10, true, InkModern), 1, 0);
        connection.Controls.Add(_overviewSync, 1, 1);
        _overviewSyncDetail.Name = "OverviewSyncDetail";
        connection.Controls.Add(_overviewSyncDetail, 1, 2);
        _connectionLine.Font = new Font("Microsoft JhengHei UI", 13f, FontStyle.Bold);
        _connectionLine.AutoEllipsis = _networkNote.AutoEllipsis = true;
        _connectionLine.UseMnemonic = _networkNote.UseMnemonic = false;
        _connectionLine.TextAlign = ContentAlignment.MiddleLeft;
        connection.Controls.Add(_connectionLine, 0, 1);
        _networkNote.Name = "ScannerConnectionNote";
        _networkNote.Font = new Font("Microsoft JhengHei UI", 9f);
        _networkNote.TextAlign = ContentAlignment.MiddleLeft;
        connection.Controls.Add(_networkNote, 0, 2);

        connectionCard.Controls.Add(connection);
        grid.Controls.Add(connectionCard, 0, 0);

        var stats = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
        for (int i = 0; i < 4; i++) stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        _total.Name = "StatTotal"; _accepted.Name = "StatAccepted";
        _duplicates.Name = "StatDuplicates"; _noReads.Name = "StatNoReads";
        stats.Controls.Add(Stat("掃描總筆數", _total, InkModern), 0, 0);
        stats.Controls.Add(Stat("有效資料", _accepted, Color.FromArgb(16, 147, 112)), 1, 0);
        stats.Controls.Add(Stat("重複掃描", _duplicates, InkModern), 2, 0);
        stats.Controls.Add(Stat("讀取失敗", _noReads, Color.FromArgb(201, 124, 48)), 3, 0);
        grid.Controls.Add(stats, 0, 1);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
        var latest = MCard();
        latest.Margin = new Padding(0, 8, 10, 0);
        var latestContent = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3 };
        latestContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        latestContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        latestContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        latestContent.Controls.Add(MLabel("最新條碼", 12, true, InkModern), 0, 0);
        _lastCode.UseMnemonic = false; // Display barcode ampersands literally.
        _lastCode.AutoSize = false;
        _lastCode.Dock = DockStyle.Fill;
        _lastCode.Font = new Font("Consolas", 13f, FontStyle.Bold);
        _lastCode.AutoEllipsis = true;
        _lastCode.TextAlign = ContentAlignment.MiddleLeft;
        latestContent.Controls.Add(_lastCode, 0, 1);
        latestContent.Controls.Add(MLabel("此為原始掃描紀錄，不代表完成過站或扣料。", 9.5f, false, MutedModern), 0, 2);
        latest.Controls.Add(latestContent);
        bottom.Controls.Add(latest, 0, 0);

        var logs = MCard();
        logs.Margin = new Padding(10, 8, 0, 0);
        var logLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        logLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        logLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var logTitle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        logTitle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
        logTitle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        logTitle.Controls.Add(MLabel("即時事件", 12, true, InkModern), 0, 0);
        var moreLogs = MLink("完整日誌 →");
        moreLogs.Click += (_, _) => SwitchPage(2);
        logTitle.Controls.Add(moreLogs, 1, 0);
        logLayout.Controls.Add(logTitle, 0, 0);
        _overviewLog.BackColor = PanelModern;
        logLayout.Controls.Add(_overviewLog, 0, 1);
        logs.Controls.Add(logLayout);
        bottom.Controls.Add(logs, 1, 0);
        grid.Controls.Add(bottom, 0, 2);
        UpdateConnectionLine();
        return page;
    }

    private Panel BuildSettings()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = BackColor, AutoScroll = true };
        var content = new TableLayoutPanel { Dock = DockStyle.Top, RowCount = 3, ColumnCount = 2, Height = 450 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 350));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

        var left = SettingsCard("掃描設備", "角色  /  端點  /  設備代號");
        left.Margin = new Padding(0, 0, 10, 8);
        var leftGrid = SettingsGrid();
        // Keep old controls as a hidden compatibility adapter for pre-v2.4 config and offline simulation.
        var compat = new Panel { Visible=false };
        var discover = MButton("搜尋 TCP 候選裝置", BlueModern, true);
        discover.Name = "DiscoverTcp"; discover.Click += (_, _) => ShowDiscovery();
        compat.Controls.AddRange(new Control[]{_mode,_host,_port,_device,_editScannerProfiles,discover,_framing,_reconnect,_idleGap});
        _mode.SelectedIndexChanged += (_, _) => RefreshDiscoveryAvailability();
        page.Controls.Add(compat);
        _edgeDevicesButton.Name = "EdgeDevicesAction";
        _edgeDevicesButton.Text = "管理全部掃描設備";
        _edgeDevicesButton.Click += (_, _) => ShowUnifiedDevices();
        AddModernField(leftGrid, "USB / TCP / COM", _edgeDevicesButton);
        _setupWizardButton.Click += (_, _) => ShowSetupWizard();
        AddModernField(leftGrid, "快速部署", _setupWizardButton);
        int summaryRow = leftGrid.RowCount++;
        leftGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        leftGrid.Controls.Add(_unifiedSummary, 0, summaryRow);
        leftGrid.SetColumnSpan(_unifiedSummary, 2);
        left.Controls.Add(leftGrid, 0, 1);
        content.Controls.Add(left, 0, 1);

        var right = SettingsCard("資料格式與儲存", "收集器參數");
        right.Margin = new Padding(10, 0, 0, 8);
        var rightGrid = SettingsGrid();
        AddModernField(rightGrid, "去重時間 (ms)", _dedup);
        AddModernField(rightGrid, "NOREAD 值", _noRead);
        AddModernField(rightGrid, "本機 API Port", _apiPort);
        var pathRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        _dbPath.Dock = DockStyle.Fill;
        pathRow.Controls.Add(_dbPath, 0, 0);
        var browse = MButton("瀏覽", BlueModern, true);
        browse.Click += (_, _) => BrowseDatabase();
        pathRow.Controls.Add(browse, 1, 0);
        AddModernField(rightGrid, "SQLite 路徑", pathRow);
        right.Controls.Add(rightGrid, 0, 1);
        content.Controls.Add(right, 1, 1);

        var save = MButton("儲存設定", BlueModern);
        save.Width = 155;
        save.Dock = DockStyle.Left;
        save.Click += (_, _) => SaveSettings();
        save.Name = "SaveDevicesAction";
        content.Controls.Add(save, 0, 0);
        _maintenanceButton.Dock = DockStyle.Right;
        _maintenanceButton.Width = 180;
        _maintenanceButton.Click += (_, _) => ShowDataMaintenance();
        content.Controls.Add(_maintenanceButton, 1, 0);
        var note = MLabel("掃描設備在此頁設定；SODA 註冊及 MQTT 連線請至「伺服器同步」。", 9, false, MutedModern);
        content.SetColumnSpan(note, 2);
        content.Controls.Add(note, 0, 2);
        page.Controls.Add(content);
        return page;
    }

    private Panel BuildLogs()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = BackColor };
        var card = MCard();
        card.Dock = DockStyle.Fill;
        page.Controls.Add(card);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4 };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 135));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 102));
        head.Controls.Add(MLabel("運作日誌   ·   畫面保留最近 160 行", 12, true, InkModern), 0, 0);
        var clear = MLink("清除畫面");
        clear.Click += (_, _) => { _logs.Clear(); _overviewLog.Clear(); };
        head.Controls.Add(clear, 1, 0);
        var folder = MLink("開啟日誌資料夾 →");
        folder.Click += (_, _) => OpenDataFolder();
        head.Controls.Add(folder, 2, 0);
        var copy = MLink("複製日誌");
        copy.Click += (_, _) => CopyDiagnosticLog();
        head.Controls.Add(copy, 3, 0);
        grid.Controls.Add(head, 0, 0);
        _logs.BackColor = PanelModern;
        _logs.Dock = DockStyle.Fill;
        grid.Controls.Add(_logs, 0, 1);
        card.Controls.Add(grid);
        return page;
    }

    private void SwitchPage(int page)
    {
        if (_overviewPage == null || _settingsPage == null || _logsPage == null || _syncPage == null) return;
        _overviewPage.Visible = page == 0;
        _settingsPage.Visible = page == 1;
        _logsPage.Visible = page == 2;
        _syncPage.Visible = page == 3;
        foreach (var (button, index) in new[] { (_overviewTab, 0), (_settingsTab, 1), (_logsTab, 2), (_syncTab, 3) })
        {
            button.BackColor = page == index ? BlueModern : BackColor;
            button.ForeColor = page == index ? Color.White : MutedModern;
            button.FlatAppearance.BorderSize = page == index ? 0 : 1;
            button.FlatAppearance.BorderColor = BorderModern;
        }
        if (page == 0) _overviewPage.BringToFront();
        if (page == 1) _settingsPage.BringToFront();
        if (page == 2) _logsPage.BringToFront();
        if (page == 3) _syncPage.BringToFront();
        UpdateConnectionLine();
    }

    private void UpdateConnectionLine()
    {
        var profiles = UnifiedDeviceModel.Read(ReadForm());
        string[] lines = profiles.Select(p => $"{RoleLabel(p.Role)}  /  {EndpointLabel(p)}  /  {p.DeviceId}").ToArray();
        if (!_unifiedSummary.Items.Cast<string>().SequenceEqual(lines))
        {
            _unifiedSummary.BeginUpdate();
            try
            {
                _unifiedSummary.Items.Clear();
                _unifiedSummary.Items.AddRange(lines);
            }
            finally { _unifiedSummary.EndUpdate(); }
        }
        _connectionLine.Text = profiles.Count == 1 ? EndpointLabel(profiles[0]) : $"已設定 {profiles.Count} 台掃描器";
        if (_collectorCts == null)
        {
            _networkNote.ForeColor = MutedModern;
            _networkNote.Text = profiles.Count == 0 ? "請先到設備設定新增掃描器"
                : profiles.Count == 1 ? $"{RoleLabel(profiles[0].Role)} · {profiles[0].DeviceId}"
                : string.Join("   ·   ", profiles.Take(2).Select(p => $"{RoleLabel(p.Role)} {EndpointLabel(p)}"))
                    + (profiles.Count > 2 ? $"   +{profiles.Count - 2}" : "");
        }
    }

    private void ShowDiscovery()
    {
        if (_mode.SelectedItem?.ToString() != "connect" || _scannerProfiles.Count > 0) return;
        if (_collectorCts != null || _simulatorCts != null)
        {
            MessageBox.Show(this, "搜尋前請先停止 Collector 與模擬器，以免探索連線影響正式收碼。",
                "停止收碼後再搜尋", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new DiscoveryDialog(_host.Text.Trim(), (int)_port.Value);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.SelectedCandidate is { } result)
        {
            _mode.SelectedItem = "connect";
            _host.Text = result.Ip;
            _port.Value = result.Port;
            if (dialog.SelectedFraming != null) _framing.SelectedItem = dialog.SelectedFraming;
            UpdateConnectionLine();
            SwitchPage(1);
            AppendLog($"已選擇 TCP 候選 {result.Ip}:{result.Port}（尚未確認設備型號，請核對 HF811）。");
            MessageBox.Show(this,
                $"已將候選 IP {result.Ip} 與 Port {result.Port} 填入表單。\n請確認設備與尾碼設定，再按「儲存設定」。",
                "套用候選設備", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private static TableLayoutPanel SettingsGrid()
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, Margin = Padding.Empty
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
        return grid;
    }

    private static TableLayoutPanel SettingsCard(string title, string subtitle)
    {
        var card = new TableLayoutPanel
        {
            BackColor = Color.White, Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12),
            ColumnCount = 1, RowCount = 2, CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        };
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, Margin = Padding.Empty };
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        heading.Controls.Add(MLabel(title, 12, true, InkModern), 0, 0);
        heading.Controls.Add(MLabel(subtitle, 8.5f, false, MutedModern), 0, 1);
        card.Controls.Add(heading, 0, 0);
        return card;
    }

    private static void AddModernField(TableLayoutPanel grid, string label, Control field, int rowHeight = 56)
    {
        int index = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeight));
        var caption = MLabel(label, 9.5f, false, InkModern);
        caption.Margin = Padding.Empty;
        grid.Controls.Add(caption, 0, index);
        field.AccessibleName = label;
        field.Dock = DockStyle.Fill;
        field.Margin = new Padding(4, 6, 2, 6);
        if (field is TextBox t) { t.Font = new Font("Segoe UI", 10); t.BorderStyle = BorderStyle.FixedSingle; }
        if (field is ComboBox cb) { cb.FlatStyle = FlatStyle.Flat; cb.Font = new Font("Segoe UI", 10); }
        if (field is NumericUpDown num) num.Font = new Font("Segoe UI", 10);
        grid.Controls.Add(field, 1, index);
    }

    private static Panel MCard() => new()
    {
        BackColor = PanelModern, Dock = DockStyle.Fill, Padding = new Padding(20, 15, 20, 15)
    };

    private static Panel Stat(string caption, Label value, Color color)
    {
        var p = MCard();
        p.Margin = new Padding(0, 0, 12, 8);
        p.Padding = new Padding(12, 8, 10, 8);
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        value.AutoSize = true;
        value.Dock = DockStyle.Top;
        value.Margin = new Padding(0, 0, 0, 6);
        value.TextAlign = ContentAlignment.MiddleLeft;
        value.Font = new Font("Segoe UI", 25, FontStyle.Bold);
        value.ForeColor = color;
        content.Controls.Add(value, 0, 0);
        var description = MLabel(caption, 10, false, MutedModern);
        description.AutoSize = true;
        description.Dock = DockStyle.Top;
        content.Controls.Add(description, 0, 1);
        p.Controls.Add(content);
        return p;
    }

    private static Label MLabel(string text, float size, bool bold, Color color) => new()
    {
        Text = text, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true, ForeColor = color, BackColor = Color.Transparent,
        Margin = new Padding(2, 2, 2, 2),
        Font = new Font("Microsoft JhengHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular)
    };

    private static Button NavButton(string title) => new()
    {
        Text = title, Width = 132, Height = 39, FlatStyle = FlatStyle.Flat,
        BackColor = Color.White, ForeColor = MutedModern, Cursor = Cursors.Hand,
        Margin = new Padding(0, 0, 7, 0), Font = new Font("Microsoft JhengHei UI", 10, FontStyle.Bold),
        FlatAppearance = { BorderSize = 0 }
    };

    private static Button MLink(string title) => new()
    {
        Text = title, FlatStyle = FlatStyle.Flat, ForeColor = BlueModern,
        BackColor = Color.White, Dock = DockStyle.Fill, Cursor = Cursors.Hand,
        TextAlign = ContentAlignment.MiddleRight, FlatAppearance = { BorderSize = 0 }
    };

    private static Button MButton(string title, Color color, bool outline = false) => new()
    {
        Text = title, BackColor = outline ? Color.White : color,
        ForeColor = outline ? color : Color.White, Dock = DockStyle.Fill,
        FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
        Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold),
        FlatAppearance = { BorderSize = outline ? 1 : 0, BorderColor = color }
    };

    private static void PrepareAction(Button button, string label, Color bg, Color? ink = null)
    {
        button.Text = label;
        button.AutoSize = false;
        button.BackColor = bg;
        button.ForeColor = ink ?? Color.White;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = ink.HasValue ? 1 : 0;
        button.FlatAppearance.BorderColor = BorderModern;
        button.Font = new Font("Microsoft JhengHei UI", 10, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
        button.Dock = DockStyle.Fill;
        button.Margin = new Padding(0, 0, 9, 0);
        button.Padding = new Padding(5, 3, 5, 3);
    }
}
