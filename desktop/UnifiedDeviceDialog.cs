using System.Drawing;
using System.Windows.Forms;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed class UnifiedDeviceDialog : Form
{
    readonly CollectorOptions _original;
    List<ScannerProfile> _rows;
    readonly DataGridView _grid=new(){Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,RowHeadersVisible=false,MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,ScrollBars=ScrollBars.Both};
    readonly PropertyGrid _detail=new(){Dock=DockStyle.Fill,ToolbarVisible=false,HelpVisible=true,PropertySort=PropertySort.Categorized};
    readonly ComboBox _kind=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=145};
    readonly ComboBox _candidate=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};
    readonly Label _note=new(){Dock=DockStyle.Fill,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
    List<LocalScanner> _local=new();
    public CollectorOptions? Result{get;private set;}
    public UnifiedDeviceDialog(CollectorOptions draft)
    {
        _original=UnifiedDeviceModel.Clone(draft);_rows=UnifiedDeviceModel.Read(draft);
        Text="掃描設備管理 · USB / TCP / COM";Font=new Font("Microsoft JhengHei UI",10);
        BackColor=Color.FromArgb(237,242,243);AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;Size=new Size(1060,690);MinimumSize=new Size(720,480);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=5};
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,52));root.RowStyles.Add(new RowStyle(SizeType.Absolute,54));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.Absolute,42));root.RowStyles.Add(new RowStyle(SizeType.Absolute,52));
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,AutoScroll=true};
        _kind.Items.AddRange(new object[]{"USB HID","TCP 主動連線","TCP 監聽","COM 序列埠"});_kind.SelectedIndex=3;
        actions.Controls.Add(_kind);AddButton(actions,"新增",Add);AddButton(actions,"移除",Remove);AddButton(actions,"掃碼自動配對",Pair);
        AddButton(actions,"搜尋 TCP",DiscoverTcp);
        AddButton(actions,"匯入範本",Import);AddButton(actions,"匯出範本",Export);
        root.Controls.Add(actions,0,0);
        var find=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1};
        find.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));find.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,132));find.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,176));
        find.Controls.Add(_candidate,0,0);
        var refresh=CandidateButton("重新偵測",RefreshCandidates);var bind=CandidateButton("新增 / 綁定候選",BindCandidate);
        refresh.Dock=bind.Dock=DockStyle.Fill;find.Controls.Add(refresh,1,0);find.Controls.Add(bind,2,0);root.Controls.Add(find,0,1);
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Vertical};
        split.Panel1.Controls.Add(_grid);split.Panel2.Controls.Add(_detail);
        split.SizeChanged+=(_,_)=>{if(split.Width>=700&&split.SplitterDistance<260)split.SplitterDistance=split.Width*55/100;};
        foreach(var col in new[]{("設備代號",140),("類型",110),("角色",90),("端點 / 路徑",260),("Port / Baud",105),("尾碼",80)})
            _grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=col.Item1,Width=col.Item2,MinimumWidth=65,SortMode=DataGridViewColumnSortMode.NotSortable});
        _grid.BackgroundColor=Color.White;_grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(237,242,243);
        _grid.SelectionChanged+=(_,_)=>SelectDetail();
        _detail.PropertyValueChanged+=(_,_)=>RefreshRows(SelectedIndex);
        root.Controls.Add(split,0,2);
        root.Controls.Add(_note,0,3);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,AutoScroll=true};
        AddButton(footer,"套用設備設定",Save);AddButton(footer,"取消",()=>{DialogResult=DialogResult.Cancel;Close();});root.Controls.Add(footer,0,4);
        Controls.Add(root);
        RefreshRows(0);
        Shown+=(_,_)=>{if(split.Width>=700)split.SplitterDistance=split.Width*55/100;RefreshCandidates();};
    }
    int SelectedIndex=>_grid.CurrentRow?.Index??-1;
    ScannerProfile? Selected=>SelectedIndex>=0&&SelectedIndex<_rows.Count?_rows[SelectedIndex]:null;
    static Button Button(string text,Action action)
    {
        var b=new Button{Text=text,AutoSize=true,Height=34,BackColor=Color.FromArgb(16,103,109),ForeColor=Color.White,FlatStyle=FlatStyle.Flat,Padding=new Padding(5,0,5,0)};
        b.FlatAppearance.BorderSize=0;b.Click+=(_,_)=>action();return b;
    }
    // Native buttons avoid the AutoSize + Dock=Fill custom-painted caption issue.
    static Button CandidateButton(string text,Action action)
    {
        var b=new Button{Text=text,AutoSize=false,UseVisualStyleBackColor=true,FlatStyle=FlatStyle.Standard,Margin=new Padding(4),TextAlign=ContentAlignment.MiddleCenter};
        b.Click+=(_,_)=>action();return b;
    }
    static void AddButton(FlowLayoutPanel panel,string text,Action click)=>panel.Controls.Add(Button(text,click));
    void SelectDetail()=>_detail.SelectedObject=Selected;
    void RefreshRows(int index)
    {
        _grid.Rows.Clear();
        foreach(var r in _rows)
            _grid.Rows.Add(r.DeviceId,r.Transport,r.Role switch {"top"=>"上掃 (top)","bottom"=>"下掃 (bottom)",_=>"手持 / 一般 (manual)"},r.Host,r.Transport=="hid"?"—":r.Transport=="serial"?r.BaudRate.ToString():r.Port.ToString(),r.Framing);
        if(index>=0&&_rows.Count>0){index=Math.Min(index,_rows.Count-1);_grid.CurrentCell=_grid.Rows[index].Cells[0];_grid.Rows[index].Selected=true;}
        SelectDetail();
        _note.Text="選候選 → 新增 / 綁定候選；已綁定的設備不會被其他 COM 覆蓋。右側 Role 選 top（上掃）/ bottom（下掃）/ manual。";
    }
    string NextId()
    {
        for(int n=1;;n++){string id="scanner-"+n;if(!_rows.Any(r=>string.Equals(r.DeviceId,id,StringComparison.OrdinalIgnoreCase)))return id;}
    }
    void Add()
    {
        string transport=new[]{"hid","tcp-connect","tcp-listen","serial"}[_kind.SelectedIndex];
        _rows.Add(new ScannerProfile{DeviceId=NextId(),Transport=transport,Host=transport is "hid" or "serial"?"":"127.0.0.1",Framing=transport=="hid"?"enter":"lf",BaudRate=9600});
        RefreshRows(_rows.Count-1);
    }
    void Remove(){if(SelectedIndex>=0){int i=SelectedIndex;_rows.RemoveAt(i);RefreshRows(i);}}
    void RefreshCandidates()
    {
        try
        {
            string? previous=_candidate.SelectedIndex>=0&&_candidate.SelectedIndex<_local.Count?_local[_candidate.SelectedIndex].Endpoint:null;
            _local=LocalScannerDiscovery.Enumerate();_candidate.Items.Clear();
            foreach(var d in _local)_candidate.Items.Add(d.Kind.ToUpperInvariant()+" · "+d.Label+" · "+d.Endpoint);
            if(_local.Count>0){int index=_local.FindIndex(d=>string.Equals(d.Endpoint,previous,StringComparison.OrdinalIgnoreCase));_candidate.SelectedIndex=Math.Max(0,index);}
            else _note.Text="未偵測到本機 HID / COM 候選。";
        }
        catch(Exception ex){_note.Text="偵測失敗："+ex.Message;}
    }
    void BindCandidate()
    {
        if(_candidate.SelectedIndex<0)return;
        var d=_local[_candidate.SelectedIndex];Bind(d.Kind,d.Endpoint,null);
    }
    void Bind(string kind,string endpoint,string? framing)
    {
        try
        {
            int count=_rows.Count;
            int index=UnifiedDeviceModel.BindLocal(_rows,SelectedIndex,kind,endpoint,framing);
            RefreshRows(index);
            _note.Text=_rows.Count>count?"已新增獨立設備："+endpoint:"已選取或綁定設備："+endpoint;
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"綁定設備失敗");}
    }
    void DiscoverTcp()
    {
        var r=Selected;
        if(r is null||r.Transport!="tcp-connect"){MessageBox.Show(this,"請先選取 TCP 主動連線設備。");return;}
        using var dialog=new DiscoveryDialog(r.Host,r.Port);
        if(dialog.ShowDialog(this)==DialogResult.OK&&dialog.SelectedCandidate is { } candidate)
        {r.Host=candidate.Ip;r.Port=candidate.Port;if(dialog.SelectedFraming!=null)r.Framing=dialog.SelectedFraming;RefreshRows(SelectedIndex);}
    }
    void Pair()
    {
        using var dialog=new ScannerPairingDialog();
        if(dialog.ShowDialog(this)==DialogResult.OK&&dialog.Endpoint!=null)Bind("hid",dialog.Endpoint,dialog.Framing);
    }
    void Save()
    {
        try
        {
            if(_original.Edge is null&&_rows.Any(r=>r.Transport=="hid")&&MessageBox.Show(this,"啟用 HID 需要 Edge 測試模式，將使用獨立資料庫；舊資料保留，舊版 HTTP 同步停用。確認？","相容模式轉換",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            Result=UnifiedDeviceModel.Apply(_original,_rows);
            DialogResult=DialogResult.OK;Close();
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"設備設定不完整");}
    }
    void Import()
    {
        try
        {
            using var dialog=new OpenFileDialog{Filter="Collector profile (*.json)|*.json",CheckFileExists=true};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            if(new FileInfo(dialog.FileName).Length>256*1024)throw new InvalidDataException("範本過大");
            var next=UnifiedDeviceModel.Import(File.ReadAllText(dialog.FileName));
            if(MessageBox.Show(this,$"匯入 {next.Count} 台設備，取代目前草稿？USB/COM 需重新綁定，本機設定尚未儲存。","匯入範本",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            _rows=next;RefreshRows(0);
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"匯入失敗");}
    }
    void Export()
    {
        try
        {
            using var dialog=new SaveFileDialog{Filter="Collector profile (*.json)|*.json",FileName="collector-devices.json",DefaultExt="json"};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            File.WriteAllText(dialog.FileName,UnifiedDeviceModel.Export(_rows));
            MessageBox.Show(this,"已匯出完整 TCP/COM 參數及 HID 角色；不包含本機 HID/COM 路徑、帳密或 UUID。");
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"匯出失敗");}
    }
}
