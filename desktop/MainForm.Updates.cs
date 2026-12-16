using System.Diagnostics;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private readonly CancellationTokenSource _updateLifetime = new();
    private System.Windows.Forms.Timer? _updateTimer;
    private UpdateSource? _source;
    private bool _editingSource;
    private UpdateMode _updateMode;
    private StableRelease? _available, _staged;
    private string _updateText = "尚未檢查。";
    private bool _updating, _installNow;
    private event Action? UpdateChanged;
    internal StableRelease? InstallAfterExit { get; private set; }
    internal bool ReopenAfterInstall => _installNow;
    internal bool ResumeBackgroundAfterInstall { get; private set; }

    private void InitializeUpdates()
    {
        try { _source = UpdateSource.Load(ReleaseUpdater.SourcePath); }
        catch (Exception ex) { _updateText = "更新已暫停，請重新設定來源。" + UpdateFailure(ex); }
        _updateMode = ReleaseUpdater.LoadMode(_source?.Channel);
        _updateTimer = new System.Windows.Forms.Timer { Interval = 15000 + Random.Shared.Next(45000) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = 6 * 60 * 60 * 1000;
            if (_updateMode is UpdateMode.Notify or UpdateMode.OnExit) await CheckReleaseAsync(false);
        };
        try
        {
            if (File.Exists(ReleaseUpdater.LastAttempt) &&
                Version.TryParse(File.ReadAllText(ReleaseUpdater.LastAttempt), out var attempted))
            {
                _updateText = StableRelease.Current >= attempted
                    ? $"已完成更新，目前版本 {StableRelease.Current}。"
                    : $"上次未完成更新至 {attempted}，請檢查 updates\\install.log。";
                AppendLog(_updateText);
                if (StableRelease.Current >= attempted) File.Delete(ReleaseUpdater.LastAttempt);
                else _tray.ShowBalloonTip(5000, "軟體更新", _updateText, ToolTipIcon.Warning);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppendLog("無法讀取更新紀錄。"); }
    }

    private async Task<bool> OfferStartupUpdateAsync()
    {
        if (_source == null || _updateMode != UpdateMode.Startup || !CanMaintainData || _updating) return false;
        // Never offer an installation while another local scanner session owns the devices.
        using var guard = new Mutex(false, "HF811Collector-Collector", out bool free);
        if (!free) return false;
        var title = Text;
        _tray.Visible = false;
        _shell!.Enabled = false;
        Text = "正在檢查更新，離線時將繼續啟動…";
        void Report() => Text = "軟體更新 · " + _updateText;
        try
        {
            using var client = new UpdateClient(_source);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_updateLifetime.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            var release = await client.CheckAsync(deadline.Token).WaitAsync(deadline.Token);
            if (!CanMaintainData || release.Version <= StableRelease.Current) return false;
            _available = release;
            var channel = _source.Channel == "stable" ? "穩定版" : "測試版";
            SetUpdateStatus($"可更新至{channel} {release.Version}。");
            if (!ReleaseUpdater.SupportsInPlace)
            {
                MessageBox.Show(this, _updateText + " 請安排 IT 在停機時更新。", "軟體更新");
                return false;
            }
            if (MessageBox.Show(this, $"發現{channel} {release.Version}，現在更新並重新開啟？\n\n" +
                "選「否」會直接繼續啟動，下次開啟再提醒。生產中不會自行安裝。",
                "啟動前更新", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            UpdateChanged += Report;
            await CheckReleaseAsync(true);
            if (_staged != release || !CanMaintainData)
            {
                if (!_closingForReal) MessageBox.Show(this, _updateText + "\n將繼續使用目前版本。", "未安裝更新");
                return false;
            }
            _installNow = true;
            ResumeBackgroundAfterInstall = _startHidden;
            await ExitApplicationAsync();
            return true;
        }
        catch (Exception ex)
        {
            SetUpdateStatus("啟動檢查未完成，繼續使用目前版本。" + UpdateFailure(ex));
            AppendLog(_updateText);
            return false;
        }
        finally
        {
            UpdateChanged -= Report;
            if (!_closingForReal && !IsDisposed)
            {
                _shell.Enabled = true;
                _tray.Visible = true;
                Text = title;
            }
        }
    }

    private void SetUpdateStatus(string message)
    {
        _updateText = message;
        UpdateChanged?.Invoke();
    }

    private async Task CheckReleaseAsync(bool installRequest)
    {
        if (_updating || _closingForReal || _editingSource || _source is null) return;
        _updating = true;
        var token = _updateLifetime.Token;
        var previous = _available;
        _staged = null;
        _available = null;
        SetUpdateStatus("正在檢查更新…");
        try
        {
            using var client = new UpdateClient(_source);
            var candidate = await client.CheckAsync(token);
            if (candidate.Version <= StableRelease.Current)
            {
                SetUpdateStatus($"已是最新版本。上次檢查 {DateTime.Now:MM/dd HH:mm}。");
                return;
            }
            _available = candidate;
            string description = $"可更新至 {candidate.Version}（{candidate.Size / 1048576d:F1} MB）";
            if (installRequest && candidate != previous)
            {
                SetUpdateStatus(description + "。發布資訊已變更，請重新確認。");
                return;
            }
            if (installRequest || _updateMode == UpdateMode.OnExit)
            {
                var progress = new Progress<int>(percent =>
                {
                    if (_updating && !token.IsCancellationRequested)
                        SetUpdateStatus($"{description}　下載中 {percent}%");
                });
                await Task.Run(() => ReleaseUpdater.DownloadAsync(client, candidate, progress, token), token);
                token.ThrowIfCancellationRequested();
                if (installRequest || _updateMode == UpdateMode.OnExit) _staged = candidate;
                SetUpdateStatus(description + "。SHA-256 已驗證。");
            }
            else SetUpdateStatus(description + "。請安排停機時段安裝。");
            if (!installRequest && previous != candidate && CanMaintainData)
                _tray.ShowBalloonTip(5000, "軟體更新", _updateText, ToolTipIcon.Info);
        }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
            SetUpdateStatus("未完成更新。" + UpdateFailure(e) + " 可稍後重試，收集不受影響。");
            AppendLog(_updateText);
        }
        finally { _updating = false; UpdateChanged?.Invoke(); }
    }

    private void ShowUpdateCenter()
    {
        if (_closingForReal || _stationActive) return;
        bool supported = ReleaseUpdater.SupportsInPlace;
        using var dialog = new Form
        {
            Text = "軟體更新", StartPosition = FormStartPosition.CenterParent, Font = Font,
            BackColor = Color.White, AutoScaleMode = AutoScaleMode.Dpi, MinimizeBox = false,
            ClientSize = new Size(650, 460), MinimumSize = new Size(590, 480)
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22),
            ColumnCount = 1, RowCount = 8 };
        dialog.Controls.Add(grid);
        foreach (int height in new[] { 43, 52, 34, 43, 72, 42, 57, 52 })
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, height));
        Label Line(string text, int row, float size = 10, bool bold = false)
        {
            var label = new Label { Text = text, Dock = DockStyle.Fill, AutoSize = false, ForeColor = Ink,
                Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular),
                TextAlign = ContentAlignment.MiddleLeft };
            grid.Controls.Add(label, 0, row);
            return label;
        }
        Line($"SMT Data Collector   {StableRelease.Current}", 0, 15, true);
        var status = Line("", 1, 10, true);
        status.ForeColor = Accent;
        Line("更新偏好（選擇後立即儲存）", 2, 10, true);
        var mode = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        mode.Items.AddRange(new object[] { "只在按下按鈕時檢查", "啟動後及每 6 小時檢查並通知",
            "啟動前提示更新，生產中不打擾（建議）" });
        if (supported) mode.Items.Add("背景下載，在系統匣選「結束程式」後自動安裝");
        mode.SelectedIndex = (int)_updateMode;
        grid.Controls.Add(mode, 0, 3);
        var hint = Line("", 4, 9.5f);
        var page = new LinkLabel { Text = "查看版本說明與安裝檔", Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, LinkColor = Accent };
        grid.Controls.Add(page, 0, 5);
        var source = Line("", 7, 9.5f);
        source.AutoEllipsis = true;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        grid.Controls.Add(buttons, 0, 6);
        var check = ActionButton("檢查更新", Accent);
        var install = ActionButton("更新並重開", Accent);
        var configure = ActionButton("設定來源", Muted);
        var close = ActionButton("關閉", Muted);
        close.DialogResult = DialogResult.Cancel;
        dialog.CancelButton = close;
        buttons.Controls.AddRange(new Control[] { check, install, configure, close });
        void RefreshView()
        {
            status.Text = _updateText;
            source.Text = _source?.Label ?? "請先設定公司內網 Gitea 更新來源。";
            configure.Enabled = !_updating;
            mode.Enabled = !_updating && _source != null;
            check.Enabled = !_updating && _source != null;
            page.Enabled = _source != null;
            install.Visible = supported;
            install.Enabled = !_updating && _available != null && CanMaintainData;
            hint.Text = !supported
                ? "所有使用者、自訂路徑或以系統管理員執行時，只提供通知。請由 IT 以相同範圍安裝。"
                : !CanMaintainData ? "收集或維護中。要立即安裝，請先停止收集、模擬與同步作業。"
                : _updateMode == UpdateMode.Startup
                    ? "下次開啟時可選擇更新並重開或稍後再說。收集及 MES 過站期間不檢查、不重開。"
                : _updateMode == UpdateMode.OnExit
                    ? "已開啟自動更新。下載完成後，從系統匣結束才會安裝。按 X 仍會繼續收集。"
                    : "下載後核對檔案大小及 SHA-256，安裝前請先儲存設定。";
        }
        page.LinkClicked += (_, _) =>
        {
            if (_source == null) return;
            string url = _source.Releases + (_available == null ? "" : $"/tag/v{_available.Version}");
            try { Process.Start(new ProcessStartInfo(url)
                    { UseShellExecute = true }); }
            catch (Exception e) { MessageBox.Show(dialog, e.Message, "無法開啟發布頁"); }
        };
        mode.SelectedIndexChanged += async (_, _) =>
        {
            var next = (UpdateMode)mode.SelectedIndex;
            if (next == _updateMode) return;
            try { ReleaseUpdater.SaveMode(next); }
            catch (Exception ex)
            {
                mode.SelectedIndex = (int)_updateMode;
                MessageBox.Show(dialog, ex.Message, "無法儲存偏好");
                return;
            }
            _updateMode = next;
            _staged = null;
            RefreshView();
            if (next is UpdateMode.Notify or UpdateMode.OnExit) await CheckReleaseAsync(false);
        };
        configure.Click += (_, _) =>
        {
            if (_updating) return;
            _editingSource = true;
            try { ConfigureUpdateSource(dialog); }
            finally { _editingSource = false; }
            mode.SelectedIndex = (int)_updateMode;
            RefreshView();
        };
        check.Click += async (_, _) => await CheckReleaseAsync(false);
        install.Click += async (_, _) =>
        {
            if (_available is null || _updating || !CanMaintainData) return;
            if (!ConfirmMaintenance(dialog, "確認更新", $"安裝 {_available.Version} 並重開程式？請先確認已儲存設定。\n更新完成後請自行啟動收集。")) return;
            await CheckReleaseAsync(true);
            if (dialog.IsDisposed || !dialog.Visible || _staged == null || !CanMaintainData) return;
            _installNow = true;
            dialog.DialogResult = DialogResult.OK;
        };
        UpdateChanged += RefreshView;
        try { RefreshView(); dialog.ShowDialog(this); }
        finally { UpdateChanged -= RefreshView; }
        if (_installNow) _ = ExitApplicationAsync();
    }
}
