using System.Drawing;
using System.Security.Cryptography;
using System.Windows.Forms;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed class ScannerPairingDialog : Form
{
    readonly string _challenge=RandomNumberGenerator.GetInt32(100000,1000000).ToString();
    readonly System.Windows.Forms.Timer _timeout=new(){Interval=30000};
    RawKeyboardWindow? _receiver;
    bool _matched;
    public string? Endpoint {get;private set;}
    public string Framing {get;private set;}="enter";
    public ScannerPairingDialog()
    {
        Text="USB 掃碼自動配對";Font=new Font("Microsoft JhengHei UI",10);
        AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;
        Size=new Size(660,340);MinimumSize=new Size(460,280);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16),ColumnCount=1,RowCount=4};
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,72));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,44));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,44));
        root.Controls.Add(new Label{Dock=DockStyle.Fill,Text="請用要綁定的掃描槍掃描下方 Code 39 測試條碼。\n僅接受此隨機配對碼，不寫入 SQLite、不上傳。請勿用一般鍵盤輸入。"},0,0);
        var barcode=new Panel{Dock=DockStyle.Fill,BackColor=Color.White};
        barcode.Paint+=(_,e)=>PaintCode(e.Graphics,barcode.ClientRectangle,_challenge);
        barcode.Resize+=(_,_)=>barcode.Invalidate();root.Controls.Add(barcode,0,1);
        root.Controls.Add(new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,Text=_challenge+"  ·  30 秒有效；雷射槍可使用相同碼的紙本條碼"},0,2);
        var cancel=new Button{Text="取消 / 手動選擇",Dock=DockStyle.Right,Width=160,DialogResult=DialogResult.Cancel};
        root.Controls.Add(cancel,0,3);CancelButton=cancel;Controls.Add(root);
        _timeout.Tick+=(_,_)=>{_timeout.Stop();DialogResult=DialogResult.Cancel;Close();};
        Shown+=(_,_)=>BeginPair();
    }
    void BeginPair()
    {
        try
        {
            var candidates=LocalScannerDiscovery.Enumerate().Where(d=>d.Kind=="hid").Select(d=>new EdgeScannerProfile{Kind="hid",Endpoint=d.Endpoint,Framing="enter"}).ToArray();
            if(candidates.Length==0)throw new InvalidOperationException("未偵測到 HID 候選設備。");
            _receiver=new RawKeyboardWindow(candidates,(d,code)=>
            {
                if(_matched||!string.Equals(code,_challenge,StringComparison.Ordinal))return;
                _matched=true;string endpoint=d.Endpoint,framing=d.Framing;
                BeginInvoke((Action)(()=>
                {
                    if(IsDisposed)return;
                    _timeout.Stop();_receiver?.Dispose();_receiver=null;
                    if(MessageBox.Show(this,"辨識到 HID 設備。確認這次掃碼來自要綁定的掃描槍？\n"+endpoint,"確認配對",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                    {Endpoint=endpoint;Framing=framing;DialogResult=DialogResult.OK;}
                    else DialogResult=DialogResult.Cancel;
                    Close();
                }));
            },pairing:true);
            _timeout.Start();
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"無法自動配對");DialogResult=DialogResult.Cancel;Close();}
    }
    // Code 39 narrow/wide patterns (digits and start/stop only); no external packages.
    internal static int[] CodeWidths(string code)
    {
        int[] enc={0x034,0x121,0x061,0x160,0x031,0x130,0x070,0x025,0x124,0x064};
        var widths=new List<int>();
        foreach(char c in "*"+code+"*")
        {
            int mask=c=='*'?0x094:enc[c-'0'];
            for(int bit=8;bit>=0;bit--)widths.Add((mask&(1<<bit))!=0?3:1);
            widths.Add(1);
        }
        return widths.ToArray();
    }
    static void PaintCode(Graphics g,Rectangle bounds,string code)
    {
        var widths=CodeWidths(code);int units=widths.Sum()+20;
        int scale=Math.Max(1,bounds.Width/units),x=bounds.X+(bounds.Width-widths.Sum()*scale)/2;
        int y=bounds.Y+12,height=Math.Max(12,bounds.Height-24);
        for(int i=0;i<widths.Length;i++){int w=widths[i]*scale;if(i%2==0)g.FillRectangle(Brushes.Black,x,y,w,height);x+=w;}
    }
    // A keyboard-wedge scanner also emits normal WinForms key events.
    // The raw input receiver must process its Enter/Tab suffix without closing the dialog.
    protected override bool ProcessDialogKey(Keys keyData)
    {
        if((keyData&Keys.KeyCode) is Keys.Enter or Keys.Tab)return true;
        return base.ProcessDialogKey(keyData);
    }
    protected override void OnFormClosed(FormClosedEventArgs e){_timeout.Stop();_timeout.Dispose();_receiver?.Dispose();base.OnFormClosed(e);}
    public static void SelfTest()
    {
        var w=CodeWidths("123456");
        if(w.Length!=80||w.Sum()!=128||w.Any(x=>x is not (1 or 3)))throw new InvalidOperationException("Code 39 pairing barcode failed");
    }
}
