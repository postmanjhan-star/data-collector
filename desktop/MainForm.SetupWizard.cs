using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private bool _offerInitialSetup;
    private readonly Button _setupWizardButton=MButton("快速設定精靈",BlueModern,true);
    private readonly ListBox _unifiedSummary = new()
    {
        Name = "DeviceSummary", AccessibleName = "已設定的掃描設備",
        Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true,
        BorderStyle = BorderStyle.FixedSingle, ForeColor = InkModern
    };
    private bool CommitDeviceDraft(CollectorOptions draft)
    {
        try
        {
            // Save a validated atomic snapshot, without touching separately stored legacy credentials.
            // Never discard a pending legacy secret silently.
            if(!string.IsNullOrWhiteSpace(_serverKey.Text))
                throw new InvalidOperationException("請先儲存或清空舊版 API Key 草稿，再套用設備設定。");
            ConfigFile.Save(draft);
            _offerInitialSetup = false;
            Apply(draft);UpdateButtons();RefreshTransportHint();return true;
        }
        catch(Exception ex){ReportError("無法套用設定",ex);return false;}
    }
    private void ShowUnifiedDevices()
    {
        if(!CanConfigureEdge)return;
        using var guard=new Mutex(false,"HF811Collector-Collector",out bool first);
        if(!first){MessageBox.Show(this,"另一個 Collector 正在運作，請先停止。");return;}
        using var dialog=new UnifiedDeviceDialog(ReadForm());
        if(dialog.ShowDialog(this)==DialogResult.OK&&dialog.Result is { } result)
            CommitDeviceDraft(result);
    }
    private void ShowSetupWizard()
    {
        if(!CanConfigureEdge)return;
        bool start=false;
        using(var guard=new Mutex(false,"HF811Collector-Collector",out bool first))
        {
            if(!first){MessageBox.Show(this,"另一個 Collector 正在運作，請先停止。");return;}
            using var wizard=new SetupWizardDialog(ReadForm());
            if(wizard.ShowDialog(this)==DialogResult.OK&&wizard.Result is { } result&&CommitDeviceDraft(result))
                start=wizard.StartAfterSave;
        }
        if(start)
        {
            StartCollector();
            if(_store is { } store && _activeEdgeConfig is { UsesEdge:true } active && active.Edge.IsManaged && active.Edge.TestMode)
            {
                using var acceptance=new ScanAcceptanceDialog(store,_activeDeviceIds,()=>ReferenceEquals(_store,store)&&_collectorCts!=null&&!_stopping);
                acceptance.ShowDialog(this);
            }
        }
    }
}
