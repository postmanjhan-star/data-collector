using System.Drawing;
using System.Windows.Forms;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed class SetupWizardDialog : Form
{
    CollectorOptions _draft;
    int _step;
    bool _devicesDone,_verified,_busy;
    bool _registered;
    string? _enrolledCollectorId;
    readonly ComboBox _environment=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};
    readonly TextBox _collector=new(){Dock=DockStyle.Fill};
    readonly Label _heading=new(){Dock=DockStyle.Fill,Font=new Font("Microsoft JhengHei UI",14,FontStyle.Bold),TextAlign=ContentAlignment.MiddleLeft};
    readonly Panel _body=new(){Dock=DockStyle.Fill,AutoScroll=true,BackColor=Color.White};
    readonly Button _back=new(){Text="上一步",AutoSize=true};
    readonly Button _next=new(){Text="下一步",AutoSize=true};
    readonly Button _cancel=new(){Text="取消",AutoSize=true};
    readonly CheckBox _start=new(){Text="儲存後立即啟動收集（正式環境須確認站點與設備）",AutoSize=true};
    readonly TextBox _results=new(){Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,Dock=DockStyle.Fill};
    public CollectorOptions? Result{get;private set;}
    public bool StartAfterSave=>_start.Checked;
    bool TestMode=>_environment.SelectedIndex==0;
    public SetupWizardDialog(CollectorOptions original)
    {
        _draft=UnifiedDeviceModel.Clone(original);
        _enrolledCollectorId=original.Edge is {IsManaged:true}?original.CollectorId:null;
        Text="Data Collector 快速設定精靈";Font=new Font("Microsoft JhengHei UI",10);
        AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;Size=new Size(780,570);MinimumSize=new Size(620,430);
        BackColor=Color.FromArgb(237,242,243);
        _environment.Items.AddRange(new object[]{"測試環境（Test）","正式環境（Production）"});_environment.SelectedIndex=_draft.Edge?.TestMode==false?1:0;
        _collector.Text=_draft.CollectorId;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16),ColumnCount=1,RowCount=3};
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,56));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.Absolute,52));
        root.Controls.Add(_heading,0,0);root.Controls.Add(_body,0,1);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false};
        footer.Controls.AddRange(new Control[]{_next,_back,_cancel});root.Controls.Add(footer,0,2);Controls.Add(root);
        _back.Click+=(_,_)=>{if(_step>0){_step--;Render();}};
        _next.Click+=(_,_)=>Advance();_cancel.Click+=(_,_)=>Close();
        FormClosing+=(_,e)=>
        {
            if(_busy){e.Cancel=true;return;}
            if(DialogResult!=DialogResult.OK&&_registered&&MessageBox.Show(this,"已向 SODA 使用註冊碼，但本機草稿尚未儲存。取消後可能需重新簽發註冊碼。確認取消？","註冊已送出",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)e.Cancel=true;
        };
        Render();
    }
    void Render()
    {
        // Detach reusable controls before disposing ephemeral page controls.
        foreach(var c in new Control[]{_environment,_collector,_start,_results})c.Parent?.Controls.Remove(c);
        foreach(Control c in _body.Controls.Cast<Control>().ToArray())c.Dispose();
        _body.Controls.Clear();
        _heading.Text=(_step+1)+"/5　"+new[]{"環境與設備身分","掃描設備","SODA / MQTT 註冊","安全連線驗證","確認與儲存"}[_step];
        _back.Enabled=_step>0;_next.Text=_step==4?"儲存設定":"下一步";
        var page=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=1,Padding=new Padding(14)};
        void Add(Control c,int height){int row=page.RowCount++;page.RowStyles.Add(new RowStyle(SizeType.Absolute,height));c.Dock=DockStyle.Fill;page.Controls.Add(c,0,row);}
        void Info(string s,int height=58)=>Add(new Label{Text=s,TextAlign=ContentAlignment.MiddleLeft},height);
        void Action(string title,Action fn){var b=new Button{Text=title,BackColor=Color.FromArgb(16,103,109),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};b.FlatAppearance.BorderSize=0;b.Click+=(_,_)=>fn();Add(b,44);}
        if(_step==0)
        {
            Info("選擇部署環境。正式與測試資料庫及憑證維持隔離。");Add(_environment,42);
            Info("Collector ID（請使用本機獨立代號，A-Z / a-z / 0-9 / _.-）",40);Add(_collector,42);
            Info("不會因選擇環境而變更已註冊帳密。切換環境須重新註冊或輸入對應憑證。",74);
        }
        else if(_step==1)
        {
            Info("USB、TCP、COM 在同一清單設定；可匯入範本、掃碼配對、搜尋 TCP。配對不寫入生產資料。",70);
            Info(string.Join("\n",UnifiedDeviceModel.Read(_draft).Select(r=>$"{r.DeviceId} · {r.Transport} · {r.Role}")),Math.Min(180,Math.Max(55,UnifiedDeviceModel.Read(_draft).Count*25)));
            Action("管理 / 匯入掃描設備",()=>
            {
                using var d=new UnifiedDeviceDialog(_draft);
                if(d.ShowDialog(this)==DialogResult.OK&&d.Result is { } result){_draft=result;_devicesDone=true;_verified=false;Render();}
            });
            Info(_devicesDone?"設備草稿已通過欄位驗證。":"請開啟設備管理，確認本機端點後套用。",46);
        }
        else if(_step==2)
        {
            Info("優先使用 SODA 管理員核發的一次性 Enrollment Code；也可手動輸入 MQTT 或匯入伺服器範本。",70);
            Action("SODA 自動註冊",Enroll);
            Action("手動設定 / 匯入伺服器範本",Manual);
            Info(_draft.Edge is {IsManaged:true} e?$"目前草稿：{(e.TestMode?"測試":"正式")} · {e.MqttHost}:{e.MqttPort} · SODA v3":"尚未完成 SODA v3 連線設定",56);
            Info("註冊碼消耗與伺服器端註冊無法由取消精靈回復；本機設定到最後一步才原子儲存。",70);
        }
        else if(_step==3)
        {
            Info("驗證 HTTPS、TCP、TLS、MQTT 認證及 ACK 訂閱 ACL。此診斷不發布掃描事件，也不代表 SODA 入庫成功。",70);
            var run=new Button{Text="執行連線驗證",Dock=DockStyle.Fill};run.Click+=async(_,_)=>await VerifyAsync(run);Add(run,44);Add(_results,210);
        }
        else
        {
            var e=_draft.Edge!;
            Info($"環境：{(e.TestMode?"測試":"正式")}\nCollector ID：{_draft.CollectorId}\n設備：{UnifiedDeviceModel.Read(_draft).Count} 台\nBroker：{e.MqttHost}:{e.MqttPort}\n連線診斷：已通過",145);
            Info("尚未驗證實際掃碼與 SODA Application ACK。測試環境若勾選啟動，會開啟實際掃碼驗收，確認指定新事件收到 ACK；正式環境不會執行此測試。",90);
            Add(_start,55);
        }
        _body.Controls.Add(page);
    }
    void Enroll()
    {
        using var dialog=new SodaEnrollmentDialog(_draft.ToCore());
        if(dialog.ShowDialog(this)!=DialogResult.OK||dialog.EnrolledEdge is null)return;
        _registered=true;
        if(dialog.EnrolledEdge.TestMode!=TestMode)
        {MessageBox.Show(this,"註冊碼環境與第 1 步不符，未套用本機草稿；請核對後重新註冊。");return;}
        _draft.Edge=dialog.EnrolledEdge;_enrolledCollectorId=_draft.CollectorId;_draft.SyncEnabled=false;_verified=false;Render();
    }
    void Manual()
    {
        var cfg=_draft.ToCore();cfg.SyncEnabled=false;
        using var dialog=new EdgeDialog(cfg,false);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        if(dialog.Options.TestMode!=TestMode){MessageBox.Show(this,"手動設定環境與第 1 步不符，未套用。");return;}
        MqttSecrets.SetConfigurationPassword(dialog.Options,dialog.PendingPassword,dialog.ClearPassword);
        _draft.Edge=dialog.Options;_draft.SyncEnabled=false;_verified=false;Render();
    }
    void Advance()
    {
        try
        {
            switch(_step)
            {
                case 0:
                    string id=_collector.Text.Trim();
                    if(!ManagedProtocol.ValidId(id))throw new ArgumentException("Collector ID 格式無效。");
                    if(id!=_draft.CollectorId){_verified=false;_draft.CollectorId=id;}
                    break;
                case 1:if(!_devicesDone)throw new ArgumentException("請先確認設備清單。");break;
                case 2:
                    if(_draft.Edge is not {IsManaged:true} edge||edge.TestMode!=TestMode||!MqttSecrets.HasConfigurationPassword(edge))
                        throw new ArgumentException("請完成所選環境的 SODA v3 設備註冊或手動設定。");
                    if(_enrolledCollectorId!=null&&!string.Equals(_enrolledCollectorId,_draft.CollectorId,StringComparison.Ordinal))throw new ArgumentException("已納管 Collector ID 變更後須使用新的 SODA 註冊碼。");
                    _draft.Validate();break;
                case 3:if(!_verified)throw new ArgumentException("請先完成並通過安全連線驗證。");break;
                case 4:
                    _draft.Validate();
                    if(!TestMode&&MessageBox.Show(this,"確認儲存正式環境設定？現有 SQLite 資料保留；如選擇啟動，請確認設備及站點。","正式環境確認",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                    Result=_draft;DialogResult=DialogResult.OK;Close();return;
            }
            _step++;Render();
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"尚未完成");}
    }
    async Task VerifyAsync(Button run)
    {
        _busy=true;_verified=false;run.Enabled=_next.Enabled=_back.Enabled=_cancel.Enabled=false;
        _results.Text="診斷中…";
        try
        {
            _draft.Validate();
            using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var items=await SodaDiagnostics.RunAsync(_draft.ToCore(),cts.Token);
            _results.Text=string.Join("\r\n",items.Select(x=>$"[{x.Status}] {x.Stage}: {x.Detail}"));
            _verified=items.All(x=>x.Status!="FAIL")&&new[]{"TCP Broker Connectivity","TLS Certificate Verification","MQTT Authentication","MQTT Topic ACL"}.All(stage=>items.Any(x=>x.Stage==stage&&x.Status=="PASS"));
        }
        catch(Exception ex){_results.Text="診斷失敗："+ex.Message;}
        finally{_busy=false;run.Enabled=_next.Enabled=_back.Enabled=_cancel.Enabled=true;}
    }
    public static void SelfTest()
    {
        using var wizard=new SetupWizardDialog(new CollectorOptions());
        if(wizard.TestMode!=true||wizard._step!=0||wizard.Result!=null)throw new InvalidOperationException("Wizard safe default failed");
    }
}
