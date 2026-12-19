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
    readonly ComboBox _role = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 175, AccessibleName = "選取設備的角色" };
    readonly System.Windows.Forms.Timer _rescan = new() { Interval = 3000 };
    readonly Button _bind;
    List<LocalScanner> _local=new();
    bool _hasEnumerated;
    public CollectorOptions? Result{get;private set;}
    public UnifiedDeviceDialog(CollectorOptions draft)
    {
        _original=UnifiedDeviceModel.Clone(draft);_rows=UnifiedDeviceModel.Read(draft);
        Text="進階 · 收集器設備清單";Font=new Font("Microsoft JhengHei UI",10);
        BackColor=Color.FromArgb(237,242,243);AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;Size=new Size(1060,690);MinimumSize=new Size(720,480);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=5};
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,52));root.RowStyles.Add(new RowStyle(SizeType.Absolute,54));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.Absolute,42));root.RowStyles.Add(new RowStyle(SizeType.Absolute,52));
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,AutoScroll=true};
        _kind.Items.AddRange(new object[]{"USB HID","TCP 主動連線","TCP 監聽","COM 序列埠"});_kind.SelectedIndex=3;
        actions.Controls.Add(_kind);AddButton(actions,"新增",Add);AddButton(actions,"移除",Remove);AddButton(actions,"掃碼確認 USB",Pair);
        AddButton(actions,"搜尋 TCP",DiscoverTcp);
        _role.Items.AddRange(new object[] { "一般 / 手持", "上掃 (top)", "下掃 (bottom)" });
        _role.SelectionChangeCommitted += (_, _) => AssignRole(_role.SelectedIndex);
        actions.Controls.Add(_role);
        _candidate.AccessibleName = "本機 USB / COM 候選";
        _candidate.DropDownWidth = 660;
        root.Controls.Add(actions,0,0);
        var find=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1};
        find.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));find.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,132));find.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,176));
        find.Controls.Add(_candidate,0,0);
        var refresh=CandidateButton("重新偵測",RefreshCandidates);_bind=CandidateButton("新增 / 綁定候選",BindCandidate);
        _bind.Enabled = false;
        _candidate.SelectedIndexChanged += (_, _) => _bind.Enabled = _candidate.SelectedIndex >= 0;
        refresh.Dock=_bind.Dock=DockStyle.Fill;find.Controls.Add(refresh,1,0);find.Controls.Add(_bind,2,0);root.Controls.Add(find,0,1);
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Vertical};
        split.Panel1.Controls.Add(_grid);split.Panel2.Controls.Add(_detail);
        split.SizeChanged+=(_,_)=>{if(split.Width>=700&&split.SplitterDistance<260)split.SplitterDistance=split.Width*55/100;};
        foreach(var col in new[]{("設備代號",125),("角色",76),("端點 / 路徑",138),("類型",105),("Port / Baud",105),("尾碼",80)})
            _grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=col.Item1,Width=col.Item2,MinimumWidth=65,SortMode=DataGridViewColumnSortMode.NotSortable});
        _grid.Columns[0].Frozen = true;
        _grid.AllowUserToDeleteRows = false;
        _grid.AccessibleName = "掃描設備草稿";
        _grid.RowTemplate.Height = 32;
        _grid.BackgroundColor=Color.White;_grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(237,242,243);
        _grid.SelectionChanged+=(_,_)=>SelectDetail();
        _detail.PropertyValueChanged+=(_,_)=>RefreshRows(SelectedIndex);
        root.Controls.Add(split,0,2);
        root.Controls.Add(_note,0,3);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,AutoScroll=true};
        AddButton(footer,"套用設備設定",Save);AddButton(footer,"取消",()=>{DialogResult=DialogResult.Cancel;Close();});root.Controls.Add(footer,0,4);
        AddButton(footer,"匯出範本",Export);
        AddButton(footer,"匯入範本",Import);
        Controls.Add(root);
        RefreshRows(0);
        _rescan.Tick += (_, _) =>
        {
            if (ContainsFocus && !_candidate.DroppedDown) RefreshCandidates();
        };
        Disposed += (_, _) => _rescan.Dispose();
        Shown += (_, _) =>
        {
            split.SplitterDistance = split.Width * 56 / 100;
            RefreshCandidates();
            _rescan.Start();
        };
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
    void SelectDetail()
    {
        _detail.SelectedObject = Selected;
        _role.Enabled = Selected != null;
        _role.SelectedIndex = Selected?.Role switch { "manual" => 0, "top" => 1, "bottom" => 2, _ => -1 };
    }

    void AssignRole(int index)
    {
        if (Selected is not { } target || index < 0 || index > 2) return;
        target.Role = new[] { "manual", "top", "bottom" }[index];
        _grid.Rows[SelectedIndex].Cells[1].Value = MainForm.RoleLabel(target.Role);
        _detail.Refresh();
        _note.Text = $"{target.DeviceId} 已設定為{MainForm.RoleLabel(target.Role)}。按「套用設備設定」儲存變更。";
    }
    void RefreshRows(int index)
    {
        _grid.Rows.Clear();
        foreach(var r in _rows)
            _grid.Rows.Add(r.DeviceId,MainForm.RoleLabel(r.Role),r.Host,r.Transport,r.Transport=="hid"?"—":r.Transport=="serial"?r.BaudRate.ToString():r.Port.ToString(),r.Framing);
        if(index>=0&&_rows.Count>0){index=Math.Min(index,_rows.Count-1);_grid.CurrentCell=_grid.Rows[index].Cells[0];_grid.Rows[index].Selected=true;}
        SelectDetail();
        _note.Text="此清單用於背景收集。網頁過站請從「設定 → 掃描與傳送設定」進入。";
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
    void Remove()
    {
        if (Selected is not { } device) return;
        int index = SelectedIndex;
        if (!string.IsNullOrWhiteSpace(device.Host) && MessageBox.Show(this,
            $"從草稿移除 {device.DeviceId}（{MainForm.RoleLabel(device.Role)} / {MainForm.EndpointLabel(device)}）？",
            "移除掃描設備", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
            != DialogResult.Yes) return;
        _rows.RemoveAt(index);
        RefreshRows(index);
    }
    void RefreshCandidates()
    {
        try { SetCandidates(LocalScannerDiscovery.Enumerate()); }
        catch (Exception ex)
        {
            SetCandidates(new List<LocalScanner>());
            _hasEnumerated = false;
            _note.Text = "偵測失敗：" + ex.Message;
        }
    }

    void SetCandidates(List<LocalScanner> detected)
    {
        if (_hasEnumerated && _local.SequenceEqual(detected)) return;
        _hasEnumerated = true;
        var previous = _candidate.SelectedIndex >= 0 ? _local[_candidate.SelectedIndex] : null;
        _local = detected;
        _candidate.BeginUpdate();
        try
        {
            _candidate.Items.Clear();
            foreach (var device in _local)
                _candidate.Items.Add(device.Kind == "serial"
                    ? $"{device.Endpoint} · {device.Label}" : $"USB · {device.Label} · {device.Endpoint}");
            // Do not silently switch to a different keyboard when the selected device disappears.
            _candidate.SelectedIndex = previous == null ? -1 : _local.FindIndex(d => d.Kind == previous.Kind &&
                string.Equals(d.Endpoint, previous.Endpoint, StringComparison.OrdinalIgnoreCase));
            if (previous == null && _candidate.SelectedIndex < 0)
            {
                var known = UsbStation.UniqueScanner(_local.Where(d => d.Kind == "hid").Select(d => d.Endpoint));
                if (known != null) _candidate.SelectedIndex = _local.FindIndex(d => d.Endpoint == known);
            }
            _bind.Enabled = _candidate.SelectedIndex >= 0;
            _note.Text = _local.Count == 0 ? "尚未找到本機 HID 或 COM。插入設備後會自動偵測。"
                : previous != null && !_bind.Enabled ? "原候選已拔除，請重新選取要綁定的設備。"
                : $"偵測到 {_local.Count} 個候選，請選取端點再按「新增 / 綁定候選」。";
        }
        finally { _candidate.EndUpdate(); }
    }

    internal static void SelfTest()
    {
        using var dialog = new UnifiedDeviceDialog(new CollectorOptions
        {
            ScannerProfiles = new() {
                new() { DeviceId = "A", Host = "COM3", Transport = "serial", Role = "top" },
                new() { DeviceId = "B", Host = "COM4", Transport = "serial" } }
        });
        dialog.RefreshRows(1);
        dialog.AssignRole(2);
        if (dialog._rows[0].Role != "top" || dialog._rows[1].Role != "bottom")
            throw new InvalidOperationException("Role changed on wrong row");
        var a = new LocalScanner("serial", "COM3", "A");
        var b = new LocalScanner("serial", "COM4", "B");
        dialog.SetCandidates(new() { a, b });
        dialog._candidate.SelectedIndex = 1;
        dialog.SetCandidates(new() { b, a });
        if (dialog._candidate.SelectedIndex != 0 || !dialog._bind.Enabled)
            throw new InvalidOperationException("Reordered candidates lost selected endpoint");
        dialog.SetCandidates(new() { a });
        if (dialog._candidate.SelectedIndex != -1 || dialog._bind.Enabled || dialog._rows[1].Host != "COM4")
            throw new InvalidOperationException("Unplug silently reassigned bound scanner");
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
            if(kind=="hid" && framing is "enter" or "tab") _rows[index].Framing = framing;
            RefreshRows(index);
            _note.Text=(_rows.Count>count?"已新增 ":"已選取 ")+_rows[index].DeviceId+"。按「套用設備設定」儲存。";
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
        var candidate = _candidate.SelectedIndex < 0 ? null : _local[_candidate.SelectedIndex];
        using var dialog=new ScannerPairingDialog(candidate?.Kind=="hid" ? candidate.Endpoint : null);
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
