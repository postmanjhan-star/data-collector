using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed record StationRow(bool Enabled, string Address, string Role, string Rate, string Framing,
    bool Listen = false, string Peer = "")
{
    public static StationRow From(ScannerProfile p) => new(true, p.Host, p.Role,
        (p.Transport == "serial" ? p.BaudRate : p.Port).ToString(), p.Framing, p.Transport == "tcp-listen", p.ExpectedPeerIp);
}

// Only the station setup is reusable. Each session still requires a fresh operator.
internal sealed class StationChoices
{
    public string Destination { get; set; } = "preview";
    public bool AutoOpen { get; set; } = true;
    // A pre-2.14 preview or MQTT draft did not consent to sending data at launch.
    public bool AutoCollect { get; set; }
    internal bool ResumeOnLaunch => ResumeMes || (AutoCollect && Destination is "preview" or "mqtt");
    public bool KeepOthers { get; set; } = true;
    // Only local endpoint fingerprints and scanner IDs. Routing belongs to SODA.
    public Dictionary<string, string> ScannerIds { get; set; } = new();
    // Null on older profiles and MES-only sessions. The MES mode never selects a broker.
    public bool? MqttTestMode { get; set; }
    internal bool ResumeMes => Destination == "mes" && AutoOpen;
    public string Source { get; set; } = "USB";
    public string Url { get; set; } = "";
    public string UsbEndpoint { get; set; } = "";
    public string UsbFraming { get; set; } = "enter";
    public string UsbRole { get; set; } = "manual";
    public List<StationRow> Com { get; set; } = new();
    public List<StationRow> Network { get; set; } = new();
    public int DedupMs { get; set; } = 1500;
    private static string FileName => Path.Combine(Path.GetDirectoryName(ConfigFile.PathName)!, "smt-inputs.json");

    internal static bool HasSaved => File.Exists(FileName);

    public static StationChoices Load(CollectorOptions options, bool usb, bool useSaved)
    {
        string template = Path.Combine(AppContext.BaseDirectory, "smt-station-page.txt");
        string old = Path.Combine(Path.GetDirectoryName(ConfigFile.PathName)!, "smt-usb-page.txt");
        if (useSaved && File.Exists(FileName))
        {
            var saved = JsonSerializer.Deserialize<StationChoices>(File.ReadAllBytes(FileName)) ??
                throw new InvalidDataException("無法讀取過站設定。");
            saved.RestoreScannerIds(options);
            saved.AlignComRows(options);
            return saved;
        }
        var profiles = UnifiedDeviceModel.Read(options);
        var result = new StationChoices
        {
            // A new enrolled SODA station should not need a NAS URL. Never change a saved route.
            Destination = options.Edge?.IsManaged == true && string.IsNullOrWhiteSpace(options.SmtStationPage)
                && !(useSaved && (File.Exists(old) || File.Exists(template))) ? "mqtt" : "preview",
            Url = useSaved && File.Exists(old) ? File.ReadAllText(old).Trim() :
                !string.IsNullOrEmpty(options.SmtStationPage) ? options.SmtStationPage :
                File.Exists(template) ? File.ReadAllText(template).Trim() : "",
            Com = profiles.Where(p => p.Transport == "serial").Select(StationRow.From).ToList(),
            Network = profiles.Where(p => p.Transport is "tcp-connect" or "tcp-listen").Select(StationRow.From).ToList()
        };
        result.Source = usb ? "USB" : result.Com.Count > 0 ? "COM" : result.Network.Count > 0 ? "Network" : "USB";
        return result;
    }

    public void Save() => AtomicConfigFile.Write(FileName, JsonSerializer.SerializeToUtf8Bytes(this));

    // Route ownership follows the reader that will actually open the port. Never
    // take the union of enabled ports from two different production settings.
    internal void AlignComRows(CollectorOptions options)
    {
        var background = UnifiedDeviceModel.Read(options).Where(p => p.Transport == "serial")
            .Select(StationRow.From).ToList();
        bool main = Destination is "mqtt" or "linked";
        var active = main ? background : Com;
        var other = main ? Com : background;
        Com = active.Concat(other.Where(row => !active.Any(a =>
            a.Address.Trim().Equals(row.Address.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Select(row => row with { Enabled = false })).ToList();
    }

    internal IReadOnlyList<ScannerProfile>? PausedReaders(CollectorOptions options)
    {
        if (Destination is "mqtt" or "linked") return null;
        if (Source == "USB")
            return string.IsNullOrEmpty(UsbEndpoint) ? Array.Empty<ScannerProfile>() :
                new[] { CollectorBinding.Usb(options, UsbEndpoint, UsbRole, UsbFraming, ScannerIds) };
        var selected = new StationInputs(this, false, forMqtt: true).Config.ScannerProfiles;
        return MqttTestMode.HasValue
            ? CollectorBinding.ForMqtt(options, selected, false, new(ScannerIds)).ScannerProfiles
            : selected;
    }

    internal void RestoreScannerIds(CollectorOptions options)
    {
        if (ScannerIds == null || ScannerIds.Any(p => p.Key.Length != 64 ||
            p.Key.Any(c => !char.IsAsciiHexDigitLower(c)) || string.IsNullOrWhiteSpace(p.Value)) ||
            ScannerIds.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ScannerIds.Count)
            throw new InvalidDataException("掃描器代號紀錄異常，請先還原備份並核對 SODA 綁定。");
        if (ScannerIds.Count != 0 || !MqttTestMode.HasValue) return;
        // 2.15 dual mode projected IDs without writing the selected rows into config.json.
        // Reconstruct the last active selection before the operator edits or reorders its rows.
        var rows = Source == "USB"
            ? new List<ScannerProfile> { CollectorBinding.Usb(options, UsbEndpoint, UsbRole, UsbFraming) }
            : new StationInputs(this, false, forMqtt: true).Config.ScannerProfiles;
        CollectorBinding.ForMqtt(options, rows, false, ScannerIds);
    }

    internal UsbStation RestoreUsb(CollectorOptions options, IEnumerable<string> connected)
    {
        if (Source == "USB" && Destination == "preview" && string.IsNullOrEmpty(UsbEndpoint) && MqttTestMode == null)
            return new(SmtStationServer.ValidatePage(Url).AbsoluteUri, "手動預覽", null, "enter", false);
        if (Destination is not ("mes" or "preview") || Source != "USB" || string.IsNullOrEmpty(UsbEndpoint) ||
            !LocalScannerDiscovery.IsBarcodeScanner(UsbEndpoint) ||
            !connected.Contains(UsbEndpoint, StringComparer.OrdinalIgnoreCase) ||
            UsbFraming is not ("enter" or "tab") || UsbRole is not ("manual" or "top" or "bottom"))
            throw new InvalidOperationException("原本的 USB 掃描器未連線或已變更。請在「掃描與傳送設定」重新確認。");
        var profile = CollectorBinding.Usb(options, UsbEndpoint, UsbRole, UsbFraming, ScannerIds);
        return new(SmtStationServer.ValidatePage(Url).AbsoluteUri, profile.DeviceId, UsbEndpoint, UsbFraming, Destination == "mes", UsbRole);
    }
}

internal sealed class StationInputs
{
    public string Url { get; }
    public bool Production { get; }
    public Settings Config { get; }
    public string Source { get; }

    public StationInputs(StationChoices choices, bool production, bool forMqtt = false)
    {
        Url = forMqtt ? "" : SmtStationServer.ValidatePage(choices.Url).AbsoluteUri;
        Production = production;
        Source = choices.Source;
        var serial = Source == "COM";
        var rows = Source switch
        {
            "COM" => choices.Com, "Network" => choices.Network,
            _ => throw new ArgumentException("請選擇 COM 或 Network。")
        };
        Config = new Settings { DedupWindowMs = serial ? choices.DedupMs : 1500,
            Edge = new EdgeOptions { TestMode = !production, PrimaryTcpEnabled = false, MqttEnabled = false } };
        var selected = rows.Where(r => r.Enabled).ToList();
        if (selected.Count is < 1 or > 16) throw new ArgumentException("請勾選 1 至 16 台掃描器。單台即可使用。");
        foreach (var row in selected)
        {
            string host = row.Address.Trim();
            if (!int.TryParse(row.Rate, out var number) || (serial ? number is < 300 or > 3000000 : number is < 1 or > 65535))
                throw new ArgumentException(serial ? "請填入有效的鮑率。" : "TCP 連接埠需介於 1 至 65535。");
            var p = new ScannerProfile { Host = host, Role = row.Role, Framing = row.Framing };
            if (serial)
            {
                if (!Regex.IsMatch(host, @"^COM[1-9][0-9]{0,3}$", RegexOptions.IgnoreCase))
                    throw new ArgumentException("請填入 COM 埠名稱，例如 COM5。");
                p.Host = host.ToUpperInvariant();
                p.Transport = "serial";
                p.DeviceId = "SMT-" + p.Host;
                p.BaudRate = number;
            }
            else
            {
                if (!IPAddress.TryParse(host, out var address) || (!row.Listen && (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))))
                    throw new ArgumentException(row.Listen ? "請填入本機監聽 IP。" : "請填入掃描器 IP。");
                p.Host = address.ToString();
                p.DeviceId = "SMT-TCP-" + (Config.ScannerProfiles.Count + 1);
                p.Port = number;
                if (row.Listen)
                {
                    if (!IPAddress.TryParse(row.Peer.Trim(), out var peer) || peer.AddressFamily != address.AddressFamily ||
                        peer.Equals(IPAddress.Any) || peer.Equals(IPAddress.IPv6Any))
                        throw new ArgumentException("監聽時請填入允許連線的掃描器 IP，並確認與本機 IP 版本相同。");
                    if (number == SmtStationServer.Port) throw new ArgumentException("3010 已保留給本機過站網頁。");
                    p.Transport = "tcp-listen";
                    p.ExpectedPeerIp = peer.ToString();
                }
            }
            Config.ScannerProfiles.Add(p);
        }
        try { ScannerProfile.ValidateAll(Config.ScannerProfiles, Config.ApiPort); }
        catch (ArgumentException error)
        {
            throw new ArgumentException("請檢查是否重複使用 COM 埠、網路位址或監聽埠，以及方向和結尾設定。", error);
        }
    }

    public async Task RunAsync(SmtStationServer server, ScanStore store, CancellationToken token, int port = SmtStationServer.Port)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        var page = server.RunAsync(linked.Token, port);
        var inputs = ScannerProfilesRunner.RunAsync(Config, store, linked.Token);
        try { await Task.WhenAny(page, inputs); }
        finally
        {
            linked.Cancel();
            await Task.WhenAll(page, inputs);
        }
    }
}
