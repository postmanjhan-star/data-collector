using HF811Collector;
using System.Text.Json;
using System.Drawing;
using System.Windows.Forms;

namespace HF811Collector.Desktop;

internal sealed class EdgeDialog : Form
{
    readonly Settings _cfg;
    readonly bool _active;
    readonly bool _devicesOnly;
    readonly CheckBox _test = new() { Text="測試模式（HTTP 禁用、MQTT 使用 test Topic）",AutoSize=true };
    readonly CheckBox _primary = new() { Text="啟用主 TCP 設備（原設備設定頁）",AutoSize=true };
    readonly ComboBox _primaryRole = new() { DropDownStyle=ComboBoxStyle.DropDownList,Width=110 };
    readonly ListBox _found = new() { Dock=DockStyle.Fill,HorizontalScrollbar=true };
    readonly DataGridView _devices = new() { Dock=DockStyle.Fill,AllowUserToAddRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None,ScrollBars=ScrollBars.Both,AllowUserToResizeColumns=true,SelectionMode=DataGridViewSelectionMode.FullRowSelect };
    readonly CheckBox _mqtt = new() { Text="啟用 MQTT",AutoSize=true };
    readonly CheckBox _managed = new() { Text="SODA 管理模式 v3（需 SODA ACK）",AutoSize=true };
    readonly CheckBox _nasReceipt = new() { Text="另需 NAS 原始資料入庫確認（不代表過站）",AutoSize=true };
    readonly TextBox _host = new() { Width=225 }, _user = new() { Width=160 }, _password = new() { Width=160,UseSystemPasswordChar=true }, _prefix = new() { Width=225 };
    readonly NumericUpDown _port = new() { Minimum=1,Maximum=65535,Width=75 };
    readonly CheckBox _tls = new() { Text="TLS",AutoSize=true }, _clearPassword = new() {Text="清除已儲存密碼",AutoSize=true};
    readonly Label _status = new() { AutoSize=true };
    readonly System.Windows.Forms.Timer _refresh = new() { Interval=1500 };
    List<LocalScanner> _local = new();
    public EdgeOptions Options {get;private set;}
    public EdgeDialog(Settings cfg,bool active,bool devicesOnly=false)
    {
        _cfg=cfg;_active=active;_devicesOnly=devicesOnly; Options=JsonSerializer.Deserialize<EdgeOptions>(JsonSerializer.Serialize(cfg.Edge))!;
        Text=devicesOnly?"掃描設備管理":"SODA / MQTT 伺服器連線";
        Font=new Font("Microsoft JhengHei UI",10); BackColor=Color.FromArgb(237,242,243);
        AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;Size=new Size(960,660);MinimumSize=new Size(640,460);
        var outer=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Padding=new Padding(12)};
        outer.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        outer.RowStyles.Add(new RowStyle(SizeType.Absolute,54));
        Controls.Add(outer);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,BackColor=Color.White,Padding=new Padding(8)};
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,64));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,36));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,64));
        var flags=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=true};
        _test.Checked=Options.TestMode; _primary.Checked=Options.PrimaryTcpEnabled;
        if(cfg.ScannerProfiles.Count>0){_primary.Checked=false;_primary.Enabled=false;_primary.Text="已使用進階 TCP / COM 清單";}
        _primaryRole.Items.AddRange(new object[]{"manual","top","bottom"});_primaryRole.SelectedItem=Options.PrimaryRole;
        flags.Controls.AddRange(new Control[]{_primary,new Label{Text="主設備角色",AutoSize=true},_primaryRole});root.Controls.Add(flags,0,0);
        var foundPanel=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=2,ColumnCount=1};
        foundPanel.RowStyles.Add(new RowStyle(SizeType.Absolute,66));foundPanel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var foundActions=new FlowLayoutPanel{Dock=DockStyle.Fill};
        var refresh=Button("重新偵測",(_,_)=>RefreshDevices());
        var add=Button("加入選取的 USB / COM",(_,_)=>AddSelected());
        foundActions.Controls.AddRange(new Control[]{refresh,add,new Label{Text="HID 為候選鍵盤介面；必須手動選取掃碼槍",AutoSize=true}});
        foundPanel.Controls.Add(foundActions,0,0);foundPanel.Controls.Add(_found,0,1);root.Controls.Add(foundPanel,0,1);
        var config=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=2,ColumnCount=1};
        config.RowStyles.Add(new RowStyle(SizeType.Absolute,66));config.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var configActions=new FlowLayoutPanel{Dock=DockStyle.Fill};
        var tcp=Button("加入 TCP 設備",(_,_)=>AddRow(new EdgeScannerProfile{Kind="tcp-connect",Endpoint="192.168.1.100",Port=55256,DeviceId="scanner-"+(_devices.Rows.Count+1),Role="top",Framing="lf"}));
        var remove=Button("移除選取",(_,_)=>{foreach(DataGridViewRow row in _devices.SelectedRows.Cast<DataGridViewRow>().ToArray())_devices.Rows.Remove(row);});
        if(cfg.ScannerProfiles.Count>0) tcp.Enabled=false;
        configActions.Controls.AddRange(new Control[]{tcp,remove,new Label{Text=cfg.ScannerProfiles.Count>0?"進階清單管理 TCP/COM；此處僅新增 HID":"上下掃請使用不同設備代號及 top / bottom 角色",AutoSize=true}});
        config.Controls.Add(configActions,0,0);config.Controls.Add(_devices,0,1);root.Controls.Add(config,0,2);
        _devices.Columns.Add(new DataGridViewComboBoxColumn{HeaderText="類型",Items={"hid","serial","tcp-connect","tcp-listen"},FillWeight=75});
        _devices.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="設備端點 / 路徑",FillWeight=230});
        _devices.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Port / Baud",FillWeight=65});
        _devices.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="設備代號",FillWeight=110});
        _devices.Columns.Add(new DataGridViewComboBoxColumn{HeaderText="角色",Items={"manual","top","bottom"},FillWeight=65});
        _devices.Columns.Add(new DataGridViewComboBoxColumn{HeaderText="尾碼",Items={"enter","tab","lf","cr","crlf","idle"},FillWeight=65});
        _devices.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="偵測狀態",ReadOnly=true,FillWeight=90});
        int[] widths={120,340,100,150,105,90,180};
        for(int i=0;i<widths.Length;i++){_devices.Columns[i].MinimumWidth=70;_devices.Columns[i].Width=widths[i];}
        _devices.RowTemplate.Height=30;
        _devices.BackgroundColor=Color.White;
        _devices.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(237,242,243);
        foreach(var d in Options.Devices)AddRow(d);
        var mqttPanel=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=2,BackColor=Color.White,Padding=new Padding(12)};
        mqttPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,155));
        mqttPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Field(string label,Control field)
        {
            int row=mqttPanel.RowCount++;
            mqttPanel.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
            mqttPanel.Controls.Add(new Label{Text=label,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft},0,row);
            field.Dock=DockStyle.Fill;field.Margin=new Padding(4,7,8,7);mqttPanel.Controls.Add(field,1,row);
        }
        _mqtt.Checked=Options.MqttEnabled;_managed.Checked=Options.ManagedMqtt;_host.Text=Options.MqttHost;_port.Value=Math.Clamp(Options.MqttPort,1,65535);_tls.Checked=Options.MqttTls;_user.Text=Options.MqttUsername;_prefix.Text=Options.MqttPrefix;
        _nasReceipt.Checked = Options.RequireNasReceipt;
        _password.PlaceholderText=MqttSecrets.HasConfigurationPassword(Options)?"已加密儲存":"首次升級請重新輸入密碼";
        var probe=Button("測試 Broker 連線",async (_,_)=>await ProbeAsync());
        var identity=Button("查看 / 複製安裝 UUID",(_,_)=>{try{string id=ManagedIdentity.LoadOrCreate(); Clipboard.SetText(id);MessageBox.Show(this,"安裝 UUID（已複製）:\n"+id+"\n請由 SODA 管理員核准及配置此設備的 MQTT 帳號與 ACL。","SODA 設備身分");}catch(Exception ex){MessageBox.Show(this,ex.Message,"無法取得安裝 UUID");}});
        Field("部署環境",_test); Field("MQTT",_mqtt); Field("SODA v3",_managed);
        Field("NAS 收件確認", _nasReceipt);
        Field("設備身分",identity); Field("Broker Host",_host); Field("Port",_port);
        Field("加密傳輸",_tls); Field("設備帳號",_user); Field("設備密碼",_password);
        Field("密碼管理",_clearPassword); Field("Topic prefix",_prefix); Field("連線測試",probe);
        var serverScroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true,BackColor=Color.White};
        serverScroll.Controls.Add(mqttPanel);
        outer.Controls.Add(devicesOnly?root:serverScroll,0,0);
        var hidden=new Panel{Visible=false};hidden.Controls.Add(devicesOnly?serverScroll:root);Controls.Add(hidden);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill};
        var save=Button("儲存設定",(_,_)=>Save());
        var cancel=Button(active?"關閉":"取消",(_,_)=>Close());
        var import=Button("匯入範本",(_,_)=>ImportProfile());
        var export=Button("匯出範本",(_,_)=>ExportProfile());
        footer.WrapContents=false;footer.AutoScroll=true;
        footer.Controls.AddRange(new Control[]{save,cancel,import,export,_status});outer.Controls.Add(footer,0,1);
        if(active)import.Enabled=false;
        if(active){flags.Enabled=false;add.Enabled=tcp.Enabled=remove.Enabled=save.Enabled=mqttPanel.Enabled=false;_devices.ReadOnly=true;}
        _refresh.Tick+=(_,_)=>RefreshDevices();if(devicesOnly){_refresh.Start();RefreshDevices();}
    }
    static Button Button(string text,EventHandler handler){var b=new Button{Text=text,AutoSize=true,Height=34,FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(16,103,109),ForeColor=Color.White,Padding=new Padding(5,0,5,0)};b.FlatAppearance.BorderSize=0;b.Click+=handler;return b;}
    void AddRow(EdgeScannerProfile d)=>_devices.Rows.Add(d.Kind,d.Endpoint,d.Port,d.DeviceId,d.Role,d.Framing,"尚未驗證");
    void AddSelected()
    {
        if(_found.SelectedIndex<0||_found.SelectedIndex>=_local.Count)return;
        var d=_local[_found.SelectedIndex];
        if(_cfg.ScannerProfiles.Count>0 && d.Kind!="hid"){MessageBox.Show(this,"COM 請使用原進階掃描器清單。");return;}
        if(_devices.Rows.Cast<DataGridViewRow>().Any(r=>string.Equals(r.Cells[1].Value?.ToString(),d.Endpoint,StringComparison.OrdinalIgnoreCase)))return;
        if(_devices.SelectedRows.Count==1 && _devices.SelectedRows[0] is { } selected && selected.Cells[0].Value?.ToString()==d.Kind && string.IsNullOrWhiteSpace(selected.Cells[1].Value?.ToString())) { selected.Cells[1].Value=d.Endpoint; RefreshDevices(); return; }
        AddRow(new EdgeScannerProfile{Kind=d.Kind,Endpoint=d.Endpoint,Port=d.Kind=="serial"?9600:0,DeviceId="scanner-"+(_devices.Rows.Count+1),Framing=d.Kind=="hid"?"enter":"lf"});
        RefreshDevices();
    }
    void RefreshDevices()
    {
        try
        {
            string? selected=_found.SelectedIndex>=0&&_found.SelectedIndex<_local.Count?_local[_found.SelectedIndex].Endpoint:null;
            var found=LocalScannerDiscovery.Enumerate();
            if(!found.SequenceEqual(_local))
            {
                _local=found;_found.Items.Clear();
                foreach(var d in _local)_found.Items.Add($"{d.Kind.ToUpperInvariant()} · {d.Label} · {d.Endpoint}");
                if(selected!=null)_found.SelectedIndex=_local.FindIndex(x=>x.Endpoint==selected);
            }
            foreach(DataGridViewRow row in _devices.Rows)
            {
                string kind=row.Cells[0].Value?.ToString()??"",endpoint=row.Cells[1].Value?.ToString()??"";
                row.Cells[6].Value=kind.StartsWith("tcp-")?"TCP 需連線驗證":_local.Any(d=>d.Kind==kind&&string.Equals(d.Endpoint,endpoint,StringComparison.OrdinalIgnoreCase))?"已偵測（候選）":"未偵測 / 離線";
            }
            if(_devicesOnly)_status.Text=$"本機候選設備 {_local.Count} 個";
        }
        catch(Exception ex){_status.Text="設備偵測失敗："+ex.Message;}
    }
    EdgeOptions ReadOptions()
    {
        _devices.EndEdit();
        var e=new EdgeOptions{TestMode=_test.Checked,PrimaryTcpEnabled=_primary.Checked,PrimaryRole=_primaryRole.Text,
            MqttEnabled=_mqtt.Checked,ManagedMqtt=_managed.Checked,RequireNasReceipt=_nasReceipt.Checked,MqttHost=_host.Text.Trim(),MqttPort=(int)_port.Value,MqttTls=_tls.Checked,MqttUsername=_user.Text.Trim(),MqttPrefix=_prefix.Text.Trim(),
            SodaServerUrl=Options.SodaServerUrl,SodaHttpsCaFile=Options.SodaHttpsCaFile,SodaHttpsRootSha256=Options.SodaHttpsRootSha256,
            MqttCaFile=Options.MqttCaFile,MqttTrustedRootSha256=Options.MqttTrustedRootSha256,MqttCaSha256Fingerprint=Options.MqttCaSha256Fingerprint,
            MqttTestPasswordDpapi=Options.MqttTestPasswordDpapi,MqttProductionPasswordDpapi=Options.MqttProductionPasswordDpapi};
        foreach(DataGridViewRow row in _devices.Rows)
        {
            string Cell(int n)=>row.Cells[n].Value?.ToString()?.Trim()??"";
            if(!int.TryParse(Cell(2),out int port))throw new ArgumentException("Port / Baud 必須是整數");
            e.Devices.Add(new EdgeScannerProfile{Kind=Cell(0),Endpoint=Cell(1),Port=port,DeviceId=Cell(3),Role=Cell(4),Framing=Cell(5)});
        }
        e.Validate(_cfg);return e;
    }
    public string? PendingPassword => _password.Text.Length > 0 ? _password.Text : null;
    public bool ClearPassword => _clearPassword.Checked;
    void Save()
    {
        try
        {
            var e=ReadOptions();
            if(e.IsManaged && (Options.TestMode != e.TestMode || Options.MqttUsername != e.MqttUsername) && _password.Text.Length==0 )
                throw new ArgumentException("切換環境或帳號時，請輸入對應設備密碼，避免沿用其他環境憑證");
            if(e.IsManaged && _clearPassword.Checked && _password.Text.Length==0)
                throw new ArgumentException("SODA v3 必須保留設備密碼");
            if(e.IsManaged && !MqttSecrets.HasConfigurationPassword(e) && _password.Text.Length==0)
                throw new ArgumentException("請輸入設備專屬 MQTT 密碼");
            if(e.MqttEnabled&&!e.MqttTls&&MessageBox.Show(this,"未使用 TLS：帳密與條碼可能以明文傳輸。僅允許受管控的可信任網路。繼續？","MQTT 安全警告",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            if(!e.TestMode&&Options.TestMode&&MessageBox.Show(this,"切換正式模式：新收碼將進入正式資料庫與已設定的傳輸端點。請確認環境與設備。","正式模式確認",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            if(e.IsManaged!=Options.IsManaged && MessageBox.Show(this,"切換 SODA 管理模式會使用獨立的掃碼資料庫；舊資料保留且不會自動補傳。請先確認 SODA v3 接收端及設備核准。","傳輸模式確認",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            Options=e;DialogResult=DialogResult.OK;Close();
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"設定無效");}
    }
    async Task ProbeAsync()
    {
        try
        {
            var e=ReadOptions();if(!e.MqttEnabled)throw new ArgumentException("請先勾選啟用 MQTT");
            if(!e.MqttTls&&MessageBox.Show(this,"測試會使用非加密 MQTT，確定？","安全警告",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            // Credential changes require explicit save first; avoid persisting secrets on a canceled dialog.
            if(_password.Text.Length>0||_clearPassword.Checked||Options.TestMode!=e.TestMode||Options.MqttUsername!=e.MqttUsername)throw new ArgumentException("請先儲存密碼設定，再重新開啟測試連線");
            // The caller (MainForm or setup wizard) holds the Collector guard for the entire modal session.
            // Acquiring the same named mutex again here would incorrectly reject every probe.
            var previous=_cfg.Edge;_cfg.Edge=e;
            try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));await MqttTransport.ProbeAsync(_cfg,timeout.Token);}
            finally{_cfg.Edge=previous;}
            if(!IsDisposed)MessageBox.Show(this,"Broker 已接受連線；未發送掃描資料，尚未驗證 SODA 訂閱。");
        }
        catch(Exception ex){if(!IsDisposed)MessageBox.Show(this,"MQTT 測試失敗："+ex.GetType().Name+" · "+ex.Message);}
    }
    void ExportProfile()
    {
        try
        {
            var e=ReadOptions();
            using var dialog=new SaveFileDialog{Filter="Collector profile (*.json)|*.json",FileName=_devicesOnly?"collector-devices.json":"collector-server.json",DefaultExt="json"};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            File.WriteAllText(dialog.FileName,DeploymentProfile.Serialize(e,_devicesOnly));
            MessageBox.Show(this,"已匯出不含帳密及安裝 UUID 的部署範本。");
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"匯出失敗");}
    }
    void ImportProfile()
    {
        try
        {
            using var dialog=new OpenFileDialog{Filter="Collector profile (*.json)|*.json",CheckFileExists=true};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            if(new FileInfo(dialog.FileName).Length>256*1024)throw new InvalidDataException("範本過大");
            var profile=DeploymentProfile.Parse(File.ReadAllText(dialog.FileName),_devicesOnly);
            if(_devicesOnly)
            {
                if(_cfg.ScannerProfiles.Count>0&&profile.Devices.Any(d=>d.Kind!="hid"))throw new InvalidDataException("此機已有進階 TCP / COM 清單，請先確認其配置。");
                if(MessageBox.Show(this,"以範本取代目前額外設備草稿？USB / COM 需重新配對；TCP 位址及設備代號須逐一確認。尚未儲存。","匯入設備",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                _devices.Rows.Clear();foreach(var d in profile.Devices)AddRow(d);
                if(_primary.Enabled)_primary.Checked=profile.PrimaryTcpEnabled;
                _primaryRole.SelectedItem=profile.PrimaryRole;RefreshDevices();
                MessageBox.Show(this,"請選取空白端點的設備列，再選本機候選設備並按加入，即可重新配對。所有端點確認後才能儲存。");
            }
            else
            {
                if(profile.TestMode!=Options.TestMode || (!string.IsNullOrWhiteSpace(Options.MqttUsername)&&
                    (!string.Equals(profile.Host,Options.MqttHost,StringComparison.OrdinalIgnoreCase)||profile.Port!=Options.MqttPort||profile.Tls!=Options.MqttTls)))
                    throw new InvalidDataException("不同環境或已註冊端點不可透過範本覆蓋；請使用 SODA 設備註冊。");
                if(MessageBox.Show(this,$"套用伺服器草稿：{profile.Host}:{profile.Port}，TLS={profile.Tls}？\n帳號、密碼、CA 及設備身分不會匯入。","匯入伺服器",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                _host.Text=profile.Host;_port.Value=profile.Port;_tls.Checked=profile.Tls;_prefix.Text=profile.Prefix;
            }
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"匯入失敗");}
    }
    protected override void OnFormClosed(FormClosedEventArgs e){_refresh.Stop();_refresh.Dispose();base.OnFormClosed(e);}
}
