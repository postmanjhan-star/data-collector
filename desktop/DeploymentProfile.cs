using HF811Collector;
using System.Text.Json;
namespace HF811Collector.Desktop;
internal sealed class DeploymentProfile
{
    public int Version { get; set; }
    public string Kind { get; set; } = "";
    public bool TestMode { get; set; }
    public bool PrimaryTcpEnabled { get; set; }
    public string PrimaryRole { get; set; } = "manual";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public bool Tls { get; set; }
    public string Prefix { get; set; } = "";
    public List<EdgeScannerProfile> Devices { get; set; } = new();
    public static string Serialize(EdgeOptions e,bool devices)
    {
        var p=new DeploymentProfile{Version=1,Kind=devices?"devices":"server"};
        if(devices)
        {
            p.PrimaryTcpEnabled=e.PrimaryTcpEnabled;p.PrimaryRole=e.PrimaryRole;
            p.Devices=e.Devices.Select(d=>new EdgeScannerProfile{Kind=d.Kind,Endpoint=d.Kind is "hid" or "serial"?"":d.Endpoint,Port=d.Port,DeviceId=d.DeviceId,Role=d.Role,Framing=d.Framing}).ToList();
        }
        else {p.TestMode=e.TestMode;p.Host=e.MqttHost;p.Port=e.MqttPort;p.Tls=e.MqttTls;p.Prefix=e.MqttPrefix;}
        return JsonSerializer.Serialize(p,new JsonSerializerOptions{WriteIndented=true});
    }
    public static DeploymentProfile Parse(string json,bool devices)
    {
        var p=JsonSerializer.Deserialize<DeploymentProfile>(json)??throw new InvalidDataException("範本空白");
        if(p.Version!=1||p.Kind!=(devices?"devices":"server")||p.Devices is null||p.Devices.Count>32)throw new InvalidDataException("範本版本或類型不相容");
        if(devices)
        {
            if(p.PrimaryRole is not ("manual" or "top" or "bottom"))throw new InvalidDataException("設備角色無效");
            foreach(var d in p.Devices)
            {
                if(d is null||d.Kind is not ("hid" or "serial" or "tcp-connect" or "tcp-listen")||d.Role is not ("manual" or "top" or "bottom")||string.IsNullOrWhiteSpace(d.DeviceId)||d.Framing is not ("enter" or "tab" or "lf" or "cr" or "crlf" or "idle"))throw new InvalidDataException("設備範本無效");
                if(d.Kind is "hid" or "serial")d.Endpoint="";
            }
        }
        else if(string.IsNullOrWhiteSpace(p.Host)||p.Port is <1 or >65535||string.IsNullOrWhiteSpace(p.Prefix))throw new InvalidDataException("伺服器範本無效");
        return p;
    }
    public static void SelfTest()
    {
        var e=new EdgeOptions{MqttUsername="SECRET_USER",MqttTestPasswordDpapi="SECRET_PASSWORD",MqttHost="broker.example",Devices=new(){new(){Kind="hid",Endpoint="LOCAL_PATH",DeviceId="scanner-1",Framing="enter"}}};
        foreach(bool devices in new[]{true,false})
        {
            string json=Serialize(e,devices);
            if(json.Contains("SECRET")||json.Contains("LOCAL_PATH"))throw new InvalidOperationException("Profile leaked credentials or local path");
            var p=Parse(json,devices);
            if(devices&&p.Devices.Single().Endpoint!="")throw new InvalidOperationException("HID requires rebinding");
            if(!devices&&p.Host!="broker.example")throw new InvalidOperationException("Server profile roundtrip failed");
        }
        try{Parse("{\"Version\":99}",true);throw new InvalidOperationException("Unknown profile version accepted");}catch(InvalidDataException){}
    }
}
