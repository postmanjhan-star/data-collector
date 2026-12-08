using HF811Collector;
using System.Text.Json;
using System.Drawing;
using System.Windows.Forms;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private EdgeOptions _edge = new();
    private RawKeyboardWindow? _rawKeyboard;
    private bool _runningTestMode;
    private bool _runningMqtt;
    private bool _runningManaged;

    private void ShowEdgeSettings()
    {
        bool active = _collectorCts != null || _simulatorCts != null || _stopping;
        using var dialog = new EdgeDialog(ReadForm().ToCore(), active);
        if (dialog.ShowDialog(this) == DialogResult.OK && !active)
        {
            _edge = dialog.Options;
            UpdateConnectionLine();
            SaveSettings();
        }
    }
    private void ClearTestingData()
    {
        if (_collectorCts != null || _simulatorCts != null || _stopping)
        { MessageBox.Show(this, "請先停止 Collector 與模擬器。"); return; }
        if (MessageBox.Show(this, "只清除目前傳輸模式的本機測試資料與 MQTT 待傳／確認紀錄。正式資料、舊版資料、設備設定及伺服器已收到的資料不會刪除。確定？",
            "清空測試資料", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        try
        {
            using var mutex = new Mutex(false, "HF811Collector-Collector", out bool first);
            if (!first) throw new InvalidOperationException("其他 Collector 正在執行");
            var cfg = ConfigFile.Load().ToCore();
            long n = ScanStore.ClearTestData(cfg.DatabasePath, cfg.Edge.IsManaged);
            _total.Text = _accepted.Text = _duplicates.Text = _noReads.Text = "0";
            _lastCode.Text = "尚無掃描紀錄";
            AppendLog($"測試資料已清空：{n} 筆；正式與舊版資料未變更。");
            MessageBox.Show(this, $"已清空 {n} 筆本機測試紀錄。");
        }
        catch (Exception ex) { ReportError("清空測試資料失敗",ex); }
    }
}
