namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private static string UpdateFailure(Exception error) => error switch
    {
        InvalidDataException => error.Message,
        OperationCanceledException => "連線逾時或已取消。",
        System.Security.Cryptography.CryptographicException => "無法讀取憑證或權杖，請重新設定。",
        System.Net.Http.HttpRequestException => "請確認網路、伺服器網址與 TLS 憑證。",
        IOException or UnauthorizedAccessException => "請確認檔案路徑、權限與磁碟空間。",
        _ => "請確認更新來源設定與伺服器回傳的發布資訊。"
    };

    private void ConfigureUpdateSource(Form owner)
    {
        var current = _source;
        using var dialog = new Form
        {
            Text = "設定更新來源", StartPosition = FormStartPosition.CenterParent, Font = Font,
            BackColor = Color.White, AutoScaleMode = AutoScaleMode.Dpi, MinimizeBox = false,
            ClientSize = new Size(640, 500), MinimumSize = new Size(575, 510)
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18),
            ColumnCount = 2, RowCount = 11 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        dialog.Controls.Add(grid);
        for (int i = 0; i < grid.RowCount; i++)
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, i == 9 ? 16 : i == 10 ? 13 : 8));
        void Field(int row, string text, Control control)
        {
            grid.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            control.Dock = DockStyle.Fill;
            grid.Controls.Add(control, 1, row);
        }
        Field(0, "更新來源", new Label { Text = "公司內網 Gitea", TextAlign = ContentAlignment.MiddleLeft });
        var server = new TextBox { PlaceholderText = "https://git.example.com:8443/git", Text = current?.Server ?? "" };
        var repo = new TextBox { PlaceholderText = "smt/data-collector", Text = current?.Repository ?? "" };
        Field(1, "伺服器網址", server);
        Field(2, "發布專案", repo);
        var channel = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        channel.Items.AddRange(["穩定版", "測試版"]);
        channel.SelectedIndex = current?.Channel == "test" ? 1 : 0;
        Field(3, "更新通道", channel);
        var token = new TextBox { UseSystemPasswordChar = true, PlaceholderText = "私有專案請輸入唯讀權杖" };
        Field(4, "Gitea 權杖", token);
        var keep = new CheckBox { Text = "沿用已儲存的權杖（取消勾選可移除）", AutoSize = true,
            Checked = current?.ProtectedToken.Length > 0 };
        Field(5, "", keep);
        var ca = new TextBox { PlaceholderText = "選填，預設使用 Windows 信任的憑證", Text = current?.CaFile ?? "" };
        var fingerprint = new TextBox { PlaceholderText = "指定 CA 時必填，由 IT 提供", Text = current?.Fingerprint ?? "" };
        Field(6, "根憑證 PEM 路徑", ca);
        Field(7, "CA SHA-256", fingerprint);
        var hint = new Label { Text = "只使用 IT 核准的來源。儲存後會清除先前待安裝的版本。", Dock = DockStyle.Fill };
        grid.Controls.Add(hint, 0, 8);
        grid.SetColumnSpan(hint, 2);
        var result = new Label { Dock = DockStyle.Fill, ForeColor = Accent };
        grid.Controls.Add(result, 0, 9);
        grid.SetColumnSpan(result, 2);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        var test = ActionButton("測試連線", Accent);
        var save = ActionButton("儲存", Accent);
        var cancel = ActionButton("取消", Muted);
        cancel.DialogResult = DialogResult.Cancel;
        dialog.CancelButton = cancel;
        buttons.Controls.AddRange([test, save, cancel]);
        grid.Controls.Add(buttons, 0, 10);
        grid.SetColumnSpan(buttons, 2);

        UpdateSource Candidate()
        {
            var source = new UpdateSource("gitea", server.Text.Trim().TrimEnd('/'), repo.Text.Trim(),
                channel.SelectedIndex == 1 ? "test" : "stable", ca.Text.Trim(),
                fingerprint.Text.Trim().Replace(":", "").ToUpperInvariant());
            source.Validate();
            if (token.Text != "") return source.WithToken(token.Text.Trim());
            if (!keep.Checked || current == null) return source;
            if (source != (current with { Channel = source.Channel, ProtectedToken = "" }))
                throw new InvalidDataException("更換來源或 CA 時請重新輸入權杖，或取消沿用。");
            return source with { ProtectedToken = current.ProtectedToken };
        }

        void RefreshFields()
        {
            keep.Enabled = token.Text.Length == 0 && current?.ProtectedToken.Length > 0;
            result.Text = "";
        }
        foreach (var field in new Control[] { server, repo, channel, token, ca, fingerprint })
            field.TextChanged += (_, _) => RefreshFields();
        keep.CheckedChanged += (_, _) => result.Text = "";
        RefreshFields();

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_updateLifetime.Token);
        test.Click += async (_, _) =>
        {
            grid.Enabled = false;
            result.Text = "正在檢查版本清單與安裝檔讀取權限…";
            try
            {
                using var client = new UpdateClient(Candidate());
                var release = await client.CheckAsync(lifetime.Token, probe: true);
                if (!lifetime.IsCancellationRequested)
                    result.Text = $"可讀取版本 {release.Version} 與安裝檔。完整 SHA-256 將於下載後驗證。";
            }
            catch (Exception ex) { if (!lifetime.IsCancellationRequested) result.Text = UpdateFailure(ex); }
            finally { if (!lifetime.IsCancellationRequested) grid.Enabled = true; }
        };
        save.Click += (_, _) =>
        {
            try
            {
                var next = Candidate();
                next.Save(ReleaseUpdater.SourcePath);
                _source = next;
                _updateMode = ReleaseUpdater.LoadMode(next.Channel);
                _available = _staged = null;
                SetUpdateStatus("已儲存來源，請重新檢查更新。");
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { result.Text = UpdateFailure(ex); }
        };
        try { dialog.ShowDialog(owner); }
        finally { lifetime.Cancel(); }
    }
}
