using System.Drawing;
using System.Windows.Forms;
using HF811Collector;
namespace HF811Collector.Desktop;

internal sealed class ScanAcceptanceDialog : Form
{
    readonly ScanStore _store;
    readonly Func<bool> _active;
    readonly ComboBox _device=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};
    readonly TextBox _code=new(){Dock=DockStyle.Fill};
    readonly Label _status=new(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};
    readonly Button _arm=new(){Text="開始等待指定掃碼",Dock=DockStyle.Fill};
    readonly System.Windows.Forms.Timer _timer=new(){Interval=500};
    long _mark,_deadline;
    string _expected="",_deviceId="";
    public ScanAcceptanceDialog(ScanStore store,IEnumerable<string> devices,Func<bool> active)
    {
        _store=store;_active=active;
        Text="測試環境 · 實際掃碼與 SODA ACK 驗收";Font=new Font("Microsoft JhengHei UI",10);
        AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;Size=new Size(650,390);MinimumSize=new Size(520,340);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16),ColumnCount=1,RowCount=6};
        foreach(int height in new[]{78,44,44,44})root.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.Absolute,46));
        root.Controls.Add(new Label{Text="請選擇設備，輸入預期的合法測試 PCB 條碼，按開始後再以掃描槍實際掃描。只接受本次新增、指定設備及條碼一致的入庫 ACK。",Dock=DockStyle.Fill},0,0);
        _device.Items.AddRange(devices.Cast<object>().ToArray());if(_device.Items.Count>0)_device.SelectedIndex=0;
        _code.PlaceholderText="輸入預期測試條碼（不會自動傳送）";
        root.Controls.Add(_device,0,1);root.Controls.Add(_code,0,2);root.Controls.Add(_arm,0,3);root.Controls.Add(_status,0,4);
        var close=new Button{Text="結束驗收",Dock=DockStyle.Right,Width=130};close.Click+=(_,_)=>Close();root.Controls.Add(close,0,5);
        Controls.Add(root);_arm.Click+=(_,_)=>Arm();_timer.Tick+=(_,_)=>Poll();
    }
    void Arm()
    {
        if(!_active()||_device.SelectedItem is not string id||string.IsNullOrWhiteSpace(_code.Text)){_status.Text="請確認 Collector 已啟動、設備與測試條碼。";return;}
        try
        {
            _mark=_store.ScanWatermark();_expected=_code.Text;_deviceId=id;_deadline=Environment.TickCount64+60000;
            _device.Enabled=_code.Enabled=_arm.Enabled=false;_status.Text="請現在掃描指定條碼；等待新事件與對應 SODA ACK。";_timer.Start();
        }
        catch(Exception ex){_status.Text=ex.Message;}
    }
    void Poll()
    {
        try
        {
            if(!_active()){Finish("Collector 已停止，尚未驗收。");return;}
            var scan=_store.FindAcceptanceScan(_mark,_deviceId,_expected);
            if(scan is {Acked:true}){Finish("PASS：指定掃碼事件收到 SODA 入庫 ACK。\nEvent ID："+scan.Value.EventId);return;}
            if(Environment.TickCount64>=_deadline){Finish(scan!=null?"已收到指定掃碼，但未收到入庫 ACK（待傳保留）。":"未收到指定掃碼。");return;}
            if(scan!=null)_status.Text="已收到指定掃碼，等待 SODA 入庫 ACK。";
        }
        catch(Exception ex){Finish("驗收失敗："+ex.Message);}
    }
    void Finish(string status){_timer.Stop();_status.Text=status;_device.Enabled=_code.Enabled=_arm.Enabled=true;}
    protected override void OnFormClosed(FormClosedEventArgs e){_timer.Stop();_timer.Dispose();base.OnFormClosed(e);}
}
