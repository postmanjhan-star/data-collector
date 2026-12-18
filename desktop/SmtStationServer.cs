using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using HF811Collector;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HF811Collector.Desktop;

// Desktop-only, loopback only. The browser owns MES writes. The ordinary HTTP
// uploader and managed MQTT receipts never count as a station pass.
internal sealed class SmtStationServer
{
    internal const int Port = 3010;
    private readonly Uri _page;
    private readonly string _protocol = "smt." + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private readonly ScanStore? _store;
    private volatile Channel<string>? _manual;
    // Only a configured scanner's exact source may pass. Never expose the HID
    // device path to the browser. Manual input is preview-only.
    private sealed record Input(string Label, string Role, string Source, bool Usb, IPAddress? Peer = null)
    {
        public bool Matches(string source) => Peer == null
            ? source.Equals(Source, StringComparison.OrdinalIgnoreCase)
            : IPEndPoint.TryParse(source, out var endpoint) && endpoint.Port > 0 &&
              endpoint.Address.MapToIPv6().Equals(Peer.MapToIPv6());
    }
    private readonly Dictionary<string, Input> _ports;
    private readonly bool _production;
    private readonly bool _operatorStart;
    private readonly bool? _mqttTest;
    private int _occupied;
    private int _offeredAutoStart;
    private volatile int _port;

    public bool IsReady => _port > 0;
    public bool HasClient => Volatile.Read(ref _occupied) != 0;
    private bool HasUsb => _ports.Values.Any(p => p.Usb);
    public string LaunchUrl => _page.AbsoluteUri + "#collector=" + _protocol;
    internal int BoundPort => _port;

    internal static Uri ValidatePage(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var page) ||
            page.Scheme is not ("http" or "https") || page.UserInfo != "" ||
            page.Query != "" || page.Fragment != "" ||
            !page.AbsolutePath.EndsWith("/smt_station_collector.html", StringComparison.Ordinal))
            throw new ArgumentException("請填入完整的 http 或 https 網址，以 /smt_station_collector.html 結尾。");
        return page;
    }

    // An isolated test has no database or MQTT connection.
    // Never carry codes into another tab.
    internal SmtStationServer(string url, string scannerId, bool physical, string role = "manual")
    {
        _page = ValidatePage(url);
        _ports = new() { [scannerId] = new Input("USB " + scannerId, physical ? role : "輸入測試", "", true) };
    }

    internal bool Preview(string code) => _store == null && !_production && code.Length is > 0 and <= 100 &&
        !code.Any(char.IsControl) && _manual?.Writer.TryWrite(code) == true;

    // A physical USB scanner can also share its MQTT store with a preview page.
    internal SmtStationServer(UsbStation usb, ScanStore store, bool? mqttTest = null)
    {
        if ((!usb.Production && mqttTest == null) || usb.Endpoint == null || !LocalScannerDiscovery.IsBarcodeScanner(usb.Endpoint))
            throw new ArgumentException("正式 USB 過站需要指定實體條碼掃描器。");
        _page = ValidatePage(usb.Url);
        _mqttTest = mqttTest;
        _production = _operatorStart = usb.Production;
        _store = store;
        _ports = new() { [usb.Id] = new Input("USB " + usb.Id, usb.Role, usb.Endpoint, true) };
    }

    // Only explicitly selected station inputs. Existing background collector
    // profiles never gain permission to forward network scans.
    internal SmtStationServer(StationInputs inputs, ScanStore store, bool? mqttTest = null)
    {
        _mqttTest = mqttTest;
        _page = ValidatePage(inputs.Url);
        _production = inputs.Production;
        _operatorStart = inputs.Production;
        _store = store;
        _ports = new(StringComparer.Ordinal);
        foreach (var p in inputs.Config.ScannerProfiles)
        {
            string address = $"{p.Host}:{p.Port}";
            _ports.Add(p.DeviceId, p.Transport switch
            {
                "serial" => new Input(p.Host, p.Role, "serial:" + p.Host, false),
                "tcp-connect" => new Input("TCP " + address, p.Role, address, false),
                "tcp-listen" => new Input("TCP " + p.ExpectedPeerIp + " → " + p.Port,
                    p.Role, "", false, IPAddress.Parse(p.ExpectedPeerIp)),
                _ => throw new ArgumentException("不支援的設備類型。")
            });
        }
    }

    internal SmtStationServer(string url, Settings cfg, ScanStore store)
    {
        _page = ValidatePage(url);
        _production = cfg.UsesEdge && !cfg.Edge.TestMode;
        _operatorStart = _production && store.OperatorId != null;
        _store = store;
        _ports = cfg.ScannerProfiles.Where(p => p.Transport == "serial")
            .ToDictionary(p => p.DeviceId.Trim(), p => new Input(p.Host.Trim(), p.Role,
                "serial:" + p.Host.Trim(), false), StringComparer.Ordinal);
        if (cfg.UsesEdge && cfg.Edge.TestMode)
        {
            foreach (var hid in cfg.Edge.Devices.Where(d => d.Kind == "hid" &&
                d.Endpoint.StartsWith(@"\\?\HID#", StringComparison.OrdinalIgnoreCase)))
                _ports.Add(hid.DeviceId, new Input("USB " + hid.DeviceId, hid.Role, hid.Endpoint, true));
        }
        if (_ports.Count == 0)
            throw new ArgumentException("主程式缺少可用掃描器。使用 USB 正式過站時，請在「設定 → 掃描與傳送設定」選擇 USB。");
        if (cfg.ApiPort == Port || cfg.ScannerProfiles.Any(p => p.Transport == "tcp-listen" && p.Port == Port))
            throw new ArgumentException("SMT 中間站需獨立使用 3010，請調整本機 API 或 TCP 監聽埠。");
    }

    public async Task RunAsync(CancellationToken stop, int port = Port)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, port));
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10) });
        app.Run(ctx => ConnectAsync(ctx, stop));
        try { await app.StartAsync(stop); }
        catch (IOException ex) { throw new IOException("無法啟動 SMT 中間站，請先關閉佔用 3010 的舊 COM 程式。", ex); }
        try
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            _port = new Uri(addresses.Addresses.Single()).Port;
            AppLog.WriteLine($"[SMT] 本機過站服務已啟動 · {(_production ? "正式" : "僅預覽")} · {_port}");
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop, app.Lifetime.ApplicationStopping);
            await Task.Delay(Timeout.Infinite, lifetime.Token);
        }
        finally
        {
            _port = 0;
            await app.StopAsync(TimeSpan.FromSeconds(5));
        }
    }

    private async Task ConnectAsync(HttpContext ctx, CancellationToken stop)
    {
        if (ctx.Request.Path != "/collector" || ctx.Request.Host.Value != $"127.0.0.1:{_port}" ||
            ctx.Request.Headers.Origin.ToString() != _page.GetLeftPart(UriPartial.Authority) ||
            !ctx.WebSockets.IsWebSocketRequest || !ctx.WebSockets.WebSocketRequestedProtocols.Contains(_protocol))
        {
            ctx.Response.StatusCode = 403;
            return;
        }
        if (Interlocked.CompareExchange(ref _occupied, 1, 0) != 0)
        {
            ctx.Response.StatusCode = 409;
            return;
        }
        try
        {
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync(_protocol);
            using var session = CancellationTokenSource.CreateLinkedTokenSource(stop, ctx.RequestAborted);
            AppLog.WriteLine("[SMT] 過站網頁已連線。");
            await StreamAsync(ws, session.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException) { }
        finally
        {
            _manual?.Writer.TryComplete();
            _manual = null;
            Interlocked.Exchange(ref _occupied, 0);
            AppLog.WriteLine("[SMT] 過站網頁已離線，重連不補送舊紀錄。");
        }
    }

    private static string Direction(Input p) => p.Role switch
    {
        "top" => "上掃", "bottom" => "下掃", _ => "一般"
    };

    // The shared MQTT database can also contain scans from other workstations or devices.
    internal string? ScanSource(RecentScan scan)
    {
        if (!_ports.TryGetValue(scan.DeviceId, out var input) || (_store != null && !input.Matches(scan.SourceAddress))) return null;
        return $"{Direction(input)} · {input.Label}";
    }

    private async Task StreamAsync(WebSocket ws, CancellationToken token)
    {
        async Task Send(object payload)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(4000);
            await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(payload).AsMemory(), WebSocketMessageType.Text, true, limit.Token);
        }
        long cursor = _store?.StationCursor() ?? 0;
        if (_store == null) _manual = Channel.CreateBounded<string>(8);
        // The paired page receives the current identity only over the authenticated loopback socket.
        // A new tab after a disconnect must explicitly resume after checking the last MES result.
        bool autoStart = _operatorStart && _store?.OperatorId != null &&
            Interlocked.Exchange(ref _offeredAutoStart, 1) == 0;
        await Send(new { type = "ready", operator_id = _store?.OperatorId, autoStart, mode = _production ? "mes" : "preview", operatorStart = _operatorStart,
            mqttEnvironment = _mqttTest is null ? null : _mqttTest.Value ? "test" : "production" });
        var closed = ws.ReceiveAsync(new ArraySegment<byte>(new byte[8]), token);
        int tick = 0;
        try
        {
            while (!closed.IsCompleted && !token.IsCancellationRequested)
            {
                if (tick++ % 10 == 0)
                {
                    IReadOnlyList<string> present = Array.Empty<string>();
                    if (_store != null && HasUsb)
                    {
                        try { present = RawKeyboardWindow.ListKeyboards(); }
                        catch (System.ComponentModel.Win32Exception) { /* Retry presence on the next heartbeat. */ }
                    }
                    var ports = _ports.Select(pair => new { port = pair.Value.Label, direction = Direction(pair.Value),
                        connected = _store == null || (pair.Value.Usb ? present.Contains(pair.Value.Source, StringComparer.OrdinalIgnoreCase)
                            : _store.StationConnected(pair.Key)) }).ToArray();
                    await Send(new { type = "status", enabled = true, ports, any_connected = ports.Any(p => p.connected) });
                }
                if (_store == null)
                {
                    while (_manual!.Reader.TryRead(out var code))
                        await Send(new { type = "scan", id = Guid.NewGuid(), code, port = _ports.Values.Single().Label,
                            direction = _ports.Values.Single().Role == "輸入測試" ? "輸入測試" : Direction(_ports.Values.Single()), noRead = code == "NOREAD", duplicate = false, time = DateTimeOffset.UtcNow });
                    await Task.WhenAny(closed, Task.Delay(100, token));
                    continue;
                }
                var rows = _store.StationAfter(cursor);
                if (rows.Count > 100) { await Send(new { type = "overflow" }); break; }
                foreach (var row in rows)
                {
                    cursor = row.Id;
                    if (!_ports.TryGetValue(row.DeviceId, out var profile) ||
                        !profile.Matches(row.Source)) continue;
                    await Send(new { type = "scan", id = row.EventId, code = row.Barcode, port = profile.Label,
                        direction = Direction(profile), noRead = row.IsNoRead, duplicate = row.IsDuplicate, time = row.ReceivedAtUtc });
                }
                await Task.WhenAny(closed, Task.Delay(100, token));
            }
            if (closed.IsCompletedSuccessfully && ws.State == WebSocketState.CloseReceived)
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", token);
        }
        finally
        {
            if (!closed.IsCompleted) ws.Abort();
            try { await closed; }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException) { }
        }
    }
}
