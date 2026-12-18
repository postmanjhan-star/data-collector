using System.Drawing;
using System.Windows.Forms;

namespace HF811Collector.Desktop;

// Dedicated visual tree: the existing Collector/SQLite lifecycle remains in MainForm.cs.
internal sealed partial class MainForm
{
    private readonly Panel _pageHost = new() { Dock = DockStyle.Fill };
    private readonly Label _scanHelp = MLabel("", 8.5f, false, MutedModern);
    private readonly Label _connectionLine = new() { AutoSize = false, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(46, 70, 96) };
    private readonly Label _networkNote = new() { AutoSize = false, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(105, 121, 140) };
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
        _shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
            GrowStyle = TableLayoutPanelGrowStyle.FixedSize,
            BackColor = BackColor, Padding = new Padding(14, 8, 14, 6)
        };
        // Implicit AutoSize columns can retain a scaled child's preferred width
        // after the window is constrained by the working area. Fill the viewport.
        _shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        _shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        _shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        Controls.Add(_shell);

        var header = new TableLayoutPanel
        {
            Name = "CollectorHeader", Dock = DockStyle.Fill, ColumnCount = 5,
            RowCount = 1, GrowStyle = TableLayoutPanelGrowStyle.FixedSize, Margin = Padding.Empty
        };
        // The header must use its 58px parent row. An implicit AutoSize row uses
        // the actions Panel's preferred height and centers text below that row.
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
        var title = MLabel("Data Collector", 15, true, InkModern);
        // WinForms can start at 144 DPI with unscaled absolute grid columns.
        header.ColumnStyles[0].Width = Math.Max(180, TextRenderer.MeasureText(title.Text, title.Font).Width + 12);
        header.ColumnStyles[1].Width = Math.Max(110, TextRenderer.MeasureText("MQTT 正式", _environmentBadge.Font).Width + 14);
        title.Name = "AppHeading";
        header.Controls.Add(title, 0, 0);
        _environmentBadge.Name = "AppSubtitle";
        header.Controls.Add(_environmentBadge, 1, 0);
        _status.AutoSize = false;
        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleRight;
        _status.AutoEllipsis = true;
        _status.Font = new Font("Microsoft JhengHei UI", 10, FontStyle.Bold);
        _status.Margin = new Padding(2, 0, 12, 0);
        header.Controls.Add(_status, 2, 0);

        var actions = new Panel
        {
            Name = "CollectorActions", Dock = DockStyle.Fill, Size = new Size(116, 46),
            MinimumSize = Size.Empty, Margin = new Padding(0, 6, 8, 6)
        };
        PrepareAction(_toggle, "繼續收集", BlueModern);
        _toggle.Name = "PauseResumeCollection";
        _toggle.Margin = Padding.Empty;
        _toggle.Click += async (_, _) => await ToggleCollectionAsync();
        actions.Controls.Add(_toggle);
        header.Controls.Add(actions, 3, 0);
        _settingsMenuButton.Name = "SettingsMenuAction";
        _settingsMenuButton.Margin = new Padding(0, 6, 0, 6);
        var menu = new ContextMenuStrip();
        var station = menu.Items.Add("掃描與傳送設定", null, async (_, _) => await ConfigureStationAsync());
        station.Name = "SmtStationSettings";
        var reopen = menu.Items.Add("開啟 MES 網頁", null, (_, _) => OpenStation());
        var sample = menu.Items.Add("輸入預覽條碼", null, (_, _) =>
        {
            string code = Microsoft.VisualBasic.Interaction.InputBox("請輸入預覽條碼，不會過站或發送 MQTT。", "預覽掃碼");
            if (code.Length > 0) ReadStationUsb(code);
        });
        menu.Opening += (_, _) =>
        {
            station.Enabled = !_stopping && !_editingStation && _previewOnly == null;
            reopen.Visible = !_stopping && _stationServer is { IsReady: true, HasClient: false };
            sample.Visible = _stationActive && _stationUsb is { Production: false } && _activeEdgeConfig == null &&
                _stationServer?.HasClient == true;
        };
        var tools = new ToolStripMenuItem("進階與工具");
        menu.Items.Add(tools);
        tools.DropDownItems.Add("收集參數與模式", null, (_, _) => SwitchPage(1));
        tools.DropDownItems.Add("MQTT 連線與舊版同步", null, (_, _) => SwitchPage(3));
        tools.DropDownItems.Add(new ToolStripSeparator());
        tools.DropDownItems.Add("運作日誌", null, (_, _) => SwitchPage(2));
        tools.DropDownItems.Add("設備狀態與統計", null, (_, _) => ShowDeviceMonitor());
        tools.DropDownItems.Add("將 SMT INI 另存為測試設定", null, (_, _) => ImportSmtIni()).Name = "ImportSmtIniAction";
        tools.DropDownItems.Add("軟體更新", null, (_, _) => ShowUpdateCenter()).Name = "UpdateCenterAction";
        _settingsMenuButton.ContextMenuStrip = menu;
        _settingsMenuButton.Click += (_, _) => menu.Show(_settingsMenuButton, new Point(0, _settingsMenuButton.Height));
        header.Controls.Add(_settingsMenuButton, 4, 0);
        _shell.Controls.Add(header, 0, 0);

        _backToScans.TextAlign = ContentAlignment.MiddleLeft;
        _backToScans.Name = "BackToScans";
        _backToScans.Click += (_, _) => SwitchPage(0);
        _shell.Controls.Add(_backToScans, 0, 1);
        _pageHost.Margin = new Padding(0, 4, 0, 2);
        _overviewPage = BuildScanOverview();
        _settingsPage = BuildSettings();
        _logsPage = BuildLogs();
        _syncPage = BuildSyncPage();
        _pageHost.Controls.AddRange(new Control[] { _overviewPage, _settingsPage, _logsPage, _syncPage });
        _shell.Controls.Add(_pageHost, 0, 2);
        _shell.Controls.Add(_scanHelp, 0, 3);
        SwitchPage(0);
        ResumeLayout(true);
    }

    private Panel BuildSettings()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = BackColor, AutoScroll = true };
        var content = new TableLayoutPanel { Dock = DockStyle.Top, RowCount = 4, ColumnCount = 2, Height = 562 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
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
        _edgeDevicesButton.Text = "掃描與傳送設定";
        _edgeDevicesButton.Click += async (_, _) => await ConfigureStationAsync();
        AddModernField(leftGrid, "USB / TCP / COM", _edgeDevicesButton);
        _setupWizardButton.Click += (_, _) =>
        {
            if (_stationConfigured) ShowDeviceMonitor();
            else ShowSetupWizard();
        };
        AddModernField(leftGrid, "設備工具", _setupWizardButton);
        int summaryRow = leftGrid.RowCount++;
        leftGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        leftGrid.Controls.Add(_unifiedSummary, 0, summaryRow);
        leftGrid.SetColumnSpan(_unifiedSummary, 2);
        left.Controls.Add(leftGrid, 0, 1);
        content.Controls.Add(left, 0, 2);

        var right = SettingsCard("資料格式與儲存", "收集器參數");
        right.Margin = new Padding(10, 0, 0, 8);
        var rightGrid = SettingsGrid();
        AddModernField(rightGrid, "去重時間 (ms)", _dedup);
        AddModernField(rightGrid, "NOREAD 值", _noRead);
        AddModernField(rightGrid, "本機 API Port", _apiPort);
        var pathRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, GrowStyle = TableLayoutPanelGrowStyle.FixedSize, Margin = Padding.Empty };
        pathRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        _dbPath.Dock = DockStyle.Fill;
        pathRow.Controls.Add(_dbPath, 0, 0);
        var browse = MButton("瀏覽", BlueModern, true);
        browse.Click += (_, _) => BrowseDatabase();
        pathRow.Controls.Add(browse, 1, 0);
        AddModernField(rightGrid, "SQLite 路徑", pathRow);
        right.Controls.Add(rightGrid, 0, 1);
        content.Controls.Add(right, 1, 2);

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
        var note = MLabel("新增掃描器或使用 MES 網頁，請在「設定 → 掃描與傳送設定」選擇用途。", 9, false, MutedModern);
        content.SetColumnSpan(note, 2);
        content.Controls.Add(note, 0, 3);
        var environment = BuildEnvironmentSettings();
        content.Controls.Add(environment, 0, 1);
        content.SetColumnSpan(environment, 2);
        page.Controls.Add(content);
        return page;
    }

    private Panel BuildLogs()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = BackColor };
        var card = MCard();
        card.Dock = DockStyle.Fill;
        page.Controls.Add(card);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, GrowStyle = TableLayoutPanelGrowStyle.FixedSize };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, GrowStyle = TableLayoutPanelGrowStyle.FixedSize };
        head.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 135));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 102));
        head.Controls.Add(MLabel("運作日誌   ·   畫面保留最近 160 行", 12, true, InkModern), 0, 0);
        var clear = MLink("清除畫面");
        clear.Click += (_, _) => _logs.Clear();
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
        _backToScans.Visible = page != 0;
        if (_shell != null) _shell.RowStyles[1].Height = page == 0 ? 0 : LogicalToDeviceUnits(36);
        _overviewPage.Visible = page == 0;
        _settingsPage.Visible = page == 1;
        _logsPage.Visible = page == 2;
        _syncPage.Visible = page == 3;
        if (page == 0) _overviewPage.BringToFront();
        if (page == 1) _settingsPage.BringToFront();
        if (page == 2) _logsPage.BringToFront();
        if (page == 3) _syncPage.BringToFront();
        UpdateConnectionLine();
    }

    private void UpdateConnectionLine()
    {
        var profiles = DisplayDevices();
        string[] lines = profiles.Select(p => $"{RoleLabel(p.Role)}  /  {EndpointLabel(p)}  /  {p.DeviceId}" +
            (p.Transport == "serial" ? $"  /  {p.BaudRate} {p.Framing.ToUpperInvariant()}" : "")).ToArray();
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
        UpdateScanSources(profiles);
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
            ColumnCount = 1, RowCount = 2, GrowStyle = TableLayoutPanelGrowStyle.FixedSize,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, GrowStyle = TableLayoutPanelGrowStyle.FixedSize, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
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
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, GrowStyle = TableLayoutPanelGrowStyle.FixedSize };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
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
