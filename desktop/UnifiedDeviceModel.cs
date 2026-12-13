using HF811Collector;
using System.Text.Json;

namespace HF811Collector.Desktop;

// One editor model. All TCP/COM entries are saved as full ScannerProfiles;
// HID alone is projected to the existing Raw Input adapter to preserve its runtime.
internal static class UnifiedDeviceModel
{
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    public static List<ScannerProfile> Read(CollectorOptions cfg)
    {
        var list=Clone(cfg.ScannerProfiles);
        if(list.Count==0 && (cfg.Edge is null || cfg.Edge.PrimaryTcpEnabled))
            list.Add(new ScannerProfile{DeviceId=cfg.DeviceId,Role=cfg.Edge?.PrimaryRole??"manual",Transport="tcp-"+cfg.Mode,
                Host=cfg.Host,Port=cfg.Port,Framing=cfg.Framing,IdleGapMs=cfg.IdleGapMs,ReconnectMs=cfg.ReconnectMs});
        if(cfg.Edge is { } edge)
            foreach(var d in edge.Devices)
                list.Add(new ScannerProfile{DeviceId=d.DeviceId,Role=d.Role,Transport=d.Kind,Host=d.Endpoint,
                    Port=d.Kind.StartsWith("tcp-")?d.Port:55256,BaudRate=d.Kind=="serial"?d.Port:115200,
                    Framing=d.Framing,IdleGapMs=cfg.IdleGapMs,ReconnectMs=cfg.ReconnectMs});
        return list;
    }
    // Existing endpoints are never replaced by candidate selection. Only an empty draft can be filled.
    public static int BindLocal(List<ScannerProfile> rows,int selectedIndex,string kind,string endpoint,string? framing)
    {
        if(kind is not ("hid" or "serial")||string.IsNullOrWhiteSpace(endpoint))throw new ArgumentException("請選擇有效的 HID / COM 候選。");
        endpoint=endpoint.Trim();
        int existing=rows.FindIndex(r=>r.Transport==kind&&string.Equals(r.Host.Trim(),endpoint,StringComparison.OrdinalIgnoreCase));
        if(existing>=0)return existing;
        ScannerProfile? target=selectedIndex>=0&&selectedIndex<rows.Count?rows[selectedIndex]:null;
        if(target is null||target.Transport!=kind||!string.IsNullOrWhiteSpace(target.Host))
        {
            int n=1;while(rows.Any(r=>string.Equals(r.DeviceId.Trim(),"scanner-"+n,StringComparison.OrdinalIgnoreCase)))n++;
            target=new ScannerProfile{DeviceId="scanner-"+n,Transport=kind,BaudRate=9600,Framing=kind=="hid"?"enter":"lf"};
            rows.Add(target);
        }
        target.Host=endpoint;if(framing!=null)target.Framing=framing;
        return rows.IndexOf(target);
    }
    public static CollectorOptions Apply(CollectorOptions original,IReadOnlyList<ScannerProfile> rows)
    {
        var cfg=Clone(original);
        if(rows.Count==0)throw new ArgumentException("至少需要一台掃描設備。");
        var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var r in rows)
            if(string.IsNullOrWhiteSpace(r.DeviceId)||!ids.Add(r.DeviceId.Trim()))throw new ArgumentException("設備代號不得空白或重複。");
        var hid=rows.Where(r=>r.Transport=="hid").ToList();
        cfg.ScannerProfiles=Clone(rows.Where(r=>r.Transport!="hid").ToList());
        if(hid.Count>0 && cfg.Edge is null)
        {
            cfg.Edge=new EdgeOptions{TestMode=true};
            cfg.SyncEnabled=false;
        }
        if(cfg.Edge is { } e)
        {
            e.PrimaryTcpEnabled=false;
            e.Devices=hid.Select(r=>new EdgeScannerProfile{Kind="hid",Endpoint=r.Host,Port=0,DeviceId=r.DeviceId.Trim(),Role=r.Role,Framing=r.Framing}).ToList();
        }
        cfg.Validate();
        return cfg;
    }
    // JSON profile intentionally excludes collector identity, credentials, CA paths, database and local device paths.
    public sealed class Profile
    {
        public int Version {get;set;}=2;
        public List<ScannerProfile> Devices {get;set;}=new();
    }
    public static string Export(IReadOnlyList<ScannerProfile> rows)
    {
        var p=new Profile{Devices=Clone(rows.ToList())};
        foreach(var r in p.Devices) if(r.Transport is "hid" or "serial")r.Host="";
        return JsonSerializer.Serialize(p,new JsonSerializerOptions{WriteIndented=true});
    }
    public static List<ScannerProfile> Import(string json)
    {
        using var doc=JsonDocument.Parse(json);
        int version=doc.RootElement.GetProperty("Version").GetInt32();
        if(version==1)
        {
            var old=DeploymentProfile.Parse(json,true);
            if(old.PrimaryTcpEnabled)throw new InvalidDataException("舊範本未包含主 TCP 端點；請重新匯出完整設備範本。");
            var temp=new CollectorOptions{Edge=new EdgeOptions{PrimaryTcpEnabled=false,Devices=old.Devices}};
            return Read(temp);
        }
        var p=JsonSerializer.Deserialize<Profile>(json)??throw new InvalidDataException("範本空白");
        if(version!=2||p.Devices is null||p.Devices.Count>48||p.Devices.Any(r=>r is null||string.IsNullOrWhiteSpace(r.DeviceId)||r.Host is null||r.Transport is not ("hid" or "serial" or "tcp-connect" or "tcp-listen")))throw new InvalidDataException("不支援的範本");
        foreach(var r in p.Devices)if(r.Transport is "hid" or "serial")r.Host="";
        return p.Devices;
    }
    public static void SelfTest()
    {
        var cfg=new CollectorOptions{DatabasePath="existing.sqlite3",Edge=new EdgeOptions{PrimaryTcpEnabled=false,Devices=new(){
            new(){Kind="tcp-connect",Endpoint="192.0.2.1",Port=55256,DeviceId="top",Role="top",Framing="lf"},
            new(){Kind="serial",Endpoint="COM7",Port=9600,DeviceId="bottom",Role="bottom",Framing="cr"},
            new(){Kind="hid",Endpoint="local-hid",DeviceId="usb",Framing="enter"}}}};
        var rows=Read(cfg);
        var migrated=Apply(cfg,rows);
        if(migrated.ScannerProfiles.Count!=2||migrated.Edge!.Devices.Count!=1||migrated.ScannerProfiles[1].BaudRate!=9600||migrated.ScannerProfiles[0].Role!="top"||migrated.DatabasePath!=cfg.DatabasePath||cfg.Edge.Devices.Count!=3)throw new InvalidOperationException("Device migration changed existing settings");
        string json=Export(rows);
        if(json.Contains("local-hid")||json.Contains("COM7")||Import(json).Count!=3)throw new InvalidOperationException("Portable device profile failed");
        var legacy=new CollectorOptions{ScannerProfiles=new(){new(){DeviceId="advanced",ExpectedPeerIp="192.0.2.2",TriggerOnHex="AA",BaudRate=38400}}};
        var round=Apply(legacy,Read(legacy));
        if(round.Edge!=null||round.ScannerProfiles[0].TriggerOnHex!="AA"||round.ScannerProfiles[0].ExpectedPeerIp!="192.0.2.2")throw new InvalidOperationException("Advanced scanner options lost");
        try{Apply(cfg,new[]{rows[0],rows[0]});throw new InvalidOperationException("Duplicate devices accepted");}catch(ArgumentException){}
        var dual=new List<ScannerProfile>();
        int top=BindLocal(dual,-1,"serial","COM3",null);dual[top].Role="top";dual[top].BaudRate=19200;
        int bottom=BindLocal(dual,top,"serial","COM4",null);dual[bottom].Role="bottom";
        if(top==bottom||dual.Count!=2||dual[top].Host!="COM3"||dual[top].BaudRate!=19200||dual[bottom].Host!="COM4")throw new InvalidOperationException("COM candidate overwrote existing device");
        if(BindLocal(dual,bottom,"serial","com3",null)!=top||dual.Count!=2)throw new InvalidOperationException("Duplicate COM candidate added");
        var roundDual=Read(Apply(new CollectorOptions(),dual));
        if(roundDual.Count!=2||roundDual[0].Role!="top"||roundDual[1].Role!="bottom"||roundDual[0].Host!="COM3"||roundDual[1].Host!="COM4"||roundDual[0].DeviceId==roundDual[1].DeviceId)throw new InvalidOperationException("Dual COM profiles failed round trip");
        var empty=new List<ScannerProfile>{new(){DeviceId="prepared",Transport="serial",Host="",Role="top"}};
        if(BindLocal(empty,0,"serial","COM3",null)!=0||empty.Count!=1||empty[0].DeviceId!="prepared"||empty[0].Role!="top")throw new InvalidOperationException("Empty draft binding failed");
        var duplicate=Clone(dual);duplicate[1].Host=" com3 ";
        try{Apply(new CollectorOptions(),duplicate);throw new InvalidOperationException("Duplicate COM accepted");}catch(ArgumentException){}
    }
}
