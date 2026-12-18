using System.Drawing;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private sealed record EnvironmentChoice(CollectorEnvironmentMode Mode)
    {
        public override string ToString() => CollectorEnvironment.Label(Mode);
    }

    private readonly ComboBox _environmentChoice = new()
    {
        Name = "EnvironmentChoice", AccessibleName = "收集環境模式",
        DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill
    };
    private readonly Button _applyEnvironmentButton = MButton("套用模式", BlueModern, true);
    private readonly Label _environmentHint = MLabel("", 9, false, MutedModern);
    private bool _applyingEnvironmentSettings;
    private bool _environmentBusy;

    private Control BuildEnvironmentSettings()
    {
        var panel = new TableLayoutPanel
        {
            Name = "EnvironmentSettings", Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2,
            BackColor = Color.White, Padding = new Padding(10, 4, 10, 4), Margin = Padding.Empty
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(MLabel("收集環境", 10, true, InkModern), 0, 0);
        _environmentChoice.Margin = new Padding(4, 6, 12, 4);
        _applyEnvironmentButton.Name = "ApplyEnvironmentAction";
        _applyEnvironmentButton.Margin = new Padding(0, 2, 0, 2);
        panel.Controls.Add(_environmentChoice, 1, 0);
        panel.Controls.Add(_applyEnvironmentButton, 2, 0);
        _environmentHint.Name = "EnvironmentSettingsHint";
        _environmentHint.Margin = new Padding(0, 3, 0, 0);
        panel.Controls.Add(_environmentHint, 0, 1);
        panel.SetColumnSpan(_environmentHint, 3);
        _environmentChoice.SelectedIndexChanged += (_, _) =>
        {
            if (!_applyingEnvironmentSettings) RefreshEnvironmentAvailability();
        };
        _applyEnvironmentButton.Click += (_, _) => ChangeEnvironment();
        ApplyEnvironmentSettings();
        return panel;
    }

    // Called after Apply(cfg), never after an unsaved dropdown change.
    private void ApplyEnvironmentSettings()
    {
        _applyingEnvironmentSettings = true;
        try
        {
            var current = CollectorEnvironment.Mode(_edge);
            _environmentChoice.Items.Clear();
            if (current == CollectorEnvironmentMode.Legacy)
                _environmentChoice.Items.Add(new EnvironmentChoice(CollectorEnvironmentMode.Legacy));
            _environmentChoice.Items.Add(new EnvironmentChoice(CollectorEnvironmentMode.Test));
            _environmentChoice.Items.Add(new EnvironmentChoice(CollectorEnvironmentMode.Production));
            _environmentChoice.SelectedItem = _environmentChoice.Items.Cast<EnvironmentChoice>()
                .Single(choice => choice.Mode == current);
        }
        finally { _applyingEnvironmentSettings = false; }
        RefreshEnvironmentAvailability();
    }

    // Called by UpdateButtons; keep the user's selected draft until it is applied or canceled.
    private void RefreshEnvironmentAvailability()
    {
        bool available = CanConfigureEdge && !_environmentBusy && !_closingForReal;
        _environmentChoice.Enabled = available;
        var current = CollectorEnvironment.Mode(_edge);
        var selected = (_environmentChoice.SelectedItem as EnvironmentChoice)?.Mode ?? current;
        _applyEnvironmentButton.Enabled = available && selected != current;
        _environmentHint.Text = !available
            ? "先暫停收集並停止模擬，再切換模式。已保存的環境決定主畫面與資料用途。"
            : selected == CollectorEnvironmentMode.Legacy
                ? "沿用既有收集與同步設定，尚未選定測試或正式環境。選擇後按「套用模式」。"
                : _edge is { ManagedMqtt: true } && selected != current
                    ? "切換環境需使用目標環境的 SODA 註冊碼。既有紀錄保留，切換後按「繼續收集」。"
                    : "此處切換收集與 SODA 環境。MES 網頁另在「掃描與傳送設定」選擇預覽或正式過站。";
    }

    private void ChangeEnvironment()
    {
        if (_environmentBusy) return;
        if (!CanConfigureEdge || _closingForReal)
        {
            MessageBox.Show(this, "請先暫停收集並停止模擬，再切換模式。", "使用模式");
            return;
        }
        if (_environmentChoice.SelectedItem is not EnvironmentChoice selection ||
            selection.Mode == CollectorEnvironment.Mode(_edge)) return;

        using var guard = new Mutex(false, "HF811Collector-Collector", out bool first);
        if (!first)
        {
            MessageBox.Show(this, "另一個 Collector 正在運作，請先停止。", "使用模式");
            return;
        }
        _environmentBusy = true;
        RefreshEnvironmentAvailability();
        try
        {
            if (!string.IsNullOrWhiteSpace(_serverKey.Text))
                throw new InvalidOperationException("請先儲存或清空尚未儲存的 API Key，再切換模式。");
            var original = UnifiedDeviceModel.Clone(ReadForm());
            CollectorEnvironment.ValidateTargetDevices(original, selection.Mode);
            bool enroll = CollectorEnvironment.RequiresEnrollment(original, selection.Mode);
            bool setupMqtt = CollectorEnvironment.RequiresMqttSetup(original, selection.Mode);
            // Reject incomplete local settings before consuming a one-time enrollment code.
            if (enroll) original.Validate();
            var prepared = enroll ? null : CollectorEnvironment.CreateDraft(original, selection.Mode);
            string target = CollectorEnvironment.Label(selection.Mode);
            string detail = $"即將套用{target}。\n既有掃描紀錄保留在原模式，不會移轉或自動補傳；套用後請按「繼續收集」。";
            if (enroll) detail += "\n\n請準備目標環境的 SODA 註冊碼，接著完成設備重新註冊。";
            else if (setupMqtt) detail += "\n\n目前 MQTT 連線將停用，請重新設定目標環境的帳號與密碼。";
            if (MessageBox.Show(this, detail, "套用使用模式", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            EdgeOptions? enrolled = null;
            if (enroll)
            {
                using var dialog = new SodaEnrollmentDialog(original.ToCore()) { Text = $"{target} · SODA 設備重新註冊" };
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.EnrolledEdge is null || dialog.Result is null) return;
                enrolled = dialog.EnrolledEdge;
            }
            var draft = prepared ?? CollectorEnvironment.CreateDraft(original, selection.Mode, enrolled);
            if (!CommitDeviceDraft(draft))
            {
                if (enrolled is not null)
                    MessageBox.Show(this, "本機模式未變更；請由 SODA 重新簽發註冊碼後再試。", "設定未儲存");
                return;
            }
            ResetScanFeed();
            RefreshOperatorMode();
            AppendLog($"已套用{target}；既有掃描紀錄保留，請按「繼續收集」。");
        }
        catch (Exception ex) { ReportError("無法切換使用模式", ex); }
        finally
        {
            _environmentBusy = false;
            ApplyEnvironmentSettings();
            UpdateButtons();
        }
    }
}
