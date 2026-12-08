using System.Drawing;
using System.Windows.Forms;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed partial class MainForm
{
    private Settings? _activeEdgeConfig;
    private readonly Label _managedBroker = MLabel("MQTT：未啟動", 10, false, MutedModern);
    private readonly Label _managedReceipt = MLabel("SODA ACK：未驗證", 10, false, MutedModern);
    private readonly TextBox _deviceSummary = new()
    {
        Dock=DockStyle.Fill, Multiline=true, ReadOnly=true, ScrollBars=ScrollBars.Vertical,
        BorderStyle=BorderStyle.None, BackColor=Color.White, ForeColor=Color.FromArgb(46,70,96),
        Font=new Font("Microsoft JhengHei UI",9.5f), TabStop=false
    };

    private void CopyInstallationIdentity()
    {
        try
        {
            string id=ManagedIdentity.LoadOrCreate();
            Clipboard.SetText(id);
            MessageBox.Show(this,"安裝 UUID 已複製：\n"+id+"\n請由 SODA 管理員配置 MQTT 帳號及核准設備。","設備身分");
        }
        catch(Exception ex){ MessageBox.Show(this,ex.Message,"無法取得 UUID"); }
    }

    private void RefreshEdgeOverview()
    {
        bool running=_collectorCts is not null && _activeEdgeConfig is not null;
        var cfg=running ? _activeEdgeConfig! : ReadForm().ToCore();
        var edge=cfg.Edge;
        string mode=edge.IsManaged ? "SODA Managed v3" : edge.MqttEnabled ? "舊版 MQTT" : cfg.SyncEnabled && !edge.TestMode ? "HTTP 同步" : "本機收碼";
        _connectionLine.Text=$"{(edge.TestMode?"測試":"正式")} · {mode} · {cfg.CollectorId}";
        var link=MqttTransport.ManagedStatus;
        _managedBroker.Text=!running ? "MQTT：未啟動" : !edge.IsManaged ? (edge.MqttEnabled?"MQTT：舊版模式，詳見日誌":"MQTT：未啟用") :
            "MQTT / ACK 訂閱："+(link.Phase switch {"ready"=>"已建立","waiting_ack"=>"已建立 · 等待 SODA ACK","connecting"=>"連線中","retry"=>"等待重連 / 確認逾時",_=>"尚未建立"});
        _managedReceipt.Text="SODA ACK：未驗證";
        _managedReceipt.ForeColor=MutedModern;
        if(running && edge.IsManaged && _store is not null)
        {
            var counts=_store.MqttCounts();
            string last=link.LastAckUtc?.ToLocalTime().ToString("HH:mm:ss") ?? "尚未收到";
            _managedReceipt.Text=$"SODA 確認 {counts.Delivered:N0} · 待確認 {counts.Pending:N0} · 本次最後 ACK {last}";
            _managedReceipt.ForeColor=link.LastAckUtc.HasValue ? Color.FromArgb(16,125,93) : MutedModern;
        }
        else if (!edge.IsManaged) _managedReceipt.Text="SODA ACK：未使用管理模式";
        _networkNote.Text="註冊核准及站點綁定請至 SODA；本機不推測核准或設備連線狀態。";
        var observed=running && _store is not null ? _store.SessionScans() : new Dictionary<string,DateTimeOffset>();
        var lines=new List<string>();
        void Add(string id,string kind,string role)
        {
            string evidence=observed.TryGetValue(id,out var at) ? "本次最後收碼 "+at.ToLocalTime().ToString("HH:mm:ss") : "本次尚無收碼";
            lines.Add($"{id}  [{kind} / {role}]\r\n  {evidence} · 連線未驗證");
        }
        if(edge.PrimaryTcpEnabled) Add(cfg.DeviceId,"TCP",edge.PrimaryRole);
        foreach(var d in edge.Devices) Add(d.DeviceId,d.Kind,d.Role);
        string summary=lines.Count==0?"未設定掃碼設備":string.Join("\r\n",lines);
        if(_deviceSummary.Text!=summary) _deviceSummary.Text=summary;
    }
}
