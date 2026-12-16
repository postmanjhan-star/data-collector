using System.Drawing;
using System.Security.Cryptography;
using System.Windows.Forms;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed class ScannerPairingDialog : Form
{
    readonly string _challenge=RandomNumberGenerator.GetInt32(100000,1000000).ToString();
    readonly System.Windows.Forms.Timer _timeout=new(){Interval=60000};
    readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    readonly string? _manualCandidate;
    RawKeyboardWindow? _receiver;
    bool _matched;
    public string? Endpoint {get;private set;}
    public string Framing {get;private set;}="enter";
    public ScannerPairingDialog(string? manualCandidate = null)
    {
        _manualCandidate = manualCandidate;
        Text="掃碼確認 USB 掃描器";Font=new Font("Microsoft JhengHei UI",10);
        AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;
        Size=new Size(790,420);MinimumSize=new Size(680,370);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16),ColumnCount=1,RowCount=4};
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,72));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,44));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,44));
        root.Controls.Add(new Label{Dock=DockStyle.Fill,Text="請用 2D BarCode Scanner 掃下方條碼，或掃手邊一張測試條碼。\n請保持視窗在前景。配對資料不儲存、不上傳。"},0,0);
        var barcode=new Panel{Dock=DockStyle.Fill,BackColor=Color.White};
        barcode.Paint+=(_,e)=>PaintCode(e.Graphics,barcode.ClientRectangle,_challenge);
        barcode.Resize+=(_,_)=>barcode.Invalidate();root.Controls.Add(barcode,0,1);
        _status.Text = _challenge + "  ·  60 秒內掃碼，尾碼請設 Enter 或 Tab";
        root.Controls.Add(_status,0,2);
        var cancel=new Button{Text="取消",Dock=DockStyle.Right,Width=160,DialogResult=DialogResult.Cancel};
        root.Controls.Add(cancel,0,3);CancelButton=cancel;Controls.Add(root);
        _timeout.Tick+=(_,_)=>{
            _timeout.Stop(); _receiver?.Dispose(); _receiver=null;
            MessageBox.Show(this,"未收到完整掃碼。請確認 USB 掃描器已連線，尾碼為 Enter 或 Tab。已辨識的設備可直接使用。","配對逾時");
            DialogResult=DialogResult.Cancel;Close();
        };
        Shown+=(_,_)=>BeginPair();
    }
    void BeginPair()
    {
        try
        {
            var candidates=RawKeyboardWindow.ListKeyboards().Where(path =>
                LocalScannerDiscovery.IsBarcodeScanner(path) ||
                (path.StartsWith(@"\\?\HID#", StringComparison.OrdinalIgnoreCase) &&
                 path.Equals(_manualCandidate, StringComparison.OrdinalIgnoreCase)))
                .Select(path=>new EdgeScannerProfile{Kind="hid",Endpoint=path,Framing="enter"}).ToArray();
            if(candidates.Length==0)throw new InvalidOperationException("找不到支援的 USB 掃描器。請確認接線，或在進階清單選取實體 HID 後再配對。");
            if (_manualCandidate != null && !LocalScannerDiscovery.IsBarcodeScanner(_manualCandidate))
                _status.Text = _challenge + "  ·  其他型號須掃描上方指定條碼";
            _receiver=new RawKeyboardWindow(candidates,(d,code)=>
            {
                if(_matched || !ContainsFocus) return;
                if (!Accepts(d.Endpoint, code, _challenge))
                {
                    _status.Text = "掃碼不符。請使用上方測試條碼。";
                    return;
                }
                _matched=true;string endpoint=d.Endpoint,framing=d.Framing;
                BeginInvoke((Action)(()=>
                {
                    if(IsDisposed)return;
                    _timeout.Stop();_receiver?.Dispose();_receiver=null;
                    if(MessageBox.Show(this,"已收到掃碼，尾碼為 " + framing + "。確認使用這支 USB 掃描器？","確認配對",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                    {Endpoint=endpoint;Framing=framing;DialogResult=DialogResult.OK;}
                    else DialogResult=DialogResult.Cancel;
                    Close();
                }));
            },pairing:true);
            _timeout.Start();
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"無法自動配對");DialogResult=DialogResult.Cancel;Close();}
    }
    internal static bool Accepts(string endpoint, string code, string challenge) =>
        LocalScannerDiscovery.IsBarcodeScanner(endpoint)
            ? !string.IsNullOrWhiteSpace(code) && code.Length <= 100 && !code.Any(char.IsControl)
            : code == challenge;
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
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) is Keys.Enter or Keys.Tab) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override bool ProcessDialogKey(Keys keyData)
    {
        if((keyData&Keys.KeyCode) is Keys.Enter or Keys.Tab)return true;
        return base.ProcessDialogKey(keyData);
    }
    protected override void OnFormClosed(FormClosedEventArgs e){_timeout.Stop();_timeout.Dispose();_receiver?.Dispose();base.OnFormClosed(e);}
    public static void SelfTest()
    {
        if (!Accepts(@"\\?\HID#VID_27DD&PID_0104#test", "TEST-123", "456789") ||
            Accepts("other","TEST-123","456789") || !Accepts("other","456789","456789"))
            throw new InvalidOperationException("USB pairing acceptance failed");
        var w=CodeWidths("123456");
        if(w.Length!=80||w.Sum()!=128||w.Any(x=>x is not (1 or 3)))throw new InvalidOperationException("Code 39 pairing barcode failed");
    }
}
