using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private void ImportSmtIni()
    {
        using var input = new OpenFileDialog
        {
            Title = "匯入 SMT_Com_Server.ini 為新測試設定",
            Filter = "SMT INI (*.ini)|*.ini", CheckFileExists = true
        };
        if (input.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var imported = SmtIniImporter.Read(input.FileName);
            string devices = string.Join("\n", imported.Configuration.ScannerProfiles.Select(p =>
                $"{p.Host} · {RoleLabel(p.Role)} · {p.DeviceId} · {p.BaudRate} baud"));
            string details = devices + "\n\n" + string.Join("\n\n", imported.Notes) +
                "\n\n下一步僅另存新設定，不更改目前設備、登入身分或執行中的收集器。";
            if (MessageBox.Show(this, details, "檢視遷移設定", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            using var output = new SaveFileDialog
            {
                Title = "另存新測試設定（不覆寫）", Filter = "Collector JSON (*.json)|*.json",
                FileName = "smt-import-test-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json", DefaultExt = "json"
            };
            if (output.ShowDialog(this) != DialogResult.OK) return;
            SmtIniImporter.WriteNew(imported, output.FileName);
            MessageBox.Show(this, "已產生新測試設定：\n" + output.FileName +
                "\n\n可用 CLI collector --config 選擇此設定驗證。請先停止舊 SMT_Com_Server，避免兩個程式爭用相同 COM 埠。\n完成實機收碼及 SODA 註冊前不會傳送正式資料。",
                "匯入完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { ReportError("SMT INI 匯入未完成", ex); }
    }
}
