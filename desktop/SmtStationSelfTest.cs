using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using HF811Collector;
using MQTTnet;
using MQTTnet.Server;

namespace HF811Collector.Desktop;

internal static class SmtStationSelfTest
{
    private const string Origin = "http://station.example.invalid";
    private const string Page = Origin + "/mes/SMT/smt_station_collector.html";

    private static void CheckStationReaderSelection()
    {
        var original = new CollectorOptions {
            CollectorId = "station-test",
            Edge = new EdgeOptions { PrimaryTcpEnabled = false, MqttEnabled = true, ManagedMqtt = true,
                TestMode = true, MqttHost = "broker.example.invalid", MqttUsername = "test" },
            ScannerProfiles = new() {
                new() { DeviceId = " existing-3 ", Transport = "serial", Host = "COM3", Role = "bottom", BaudRate = 9600, Framing = "cr" },
                new() { DeviceId = "existing-5", Transport = "serial", Host = "COM5", Framing = "lf" } }
        };
        var saved = new StationChoices { Source = "COM", Destination = "mes", MqttTestMode = true,
            Url = Page, Com = new() { new(true, "COM3", "top", "115200", "lf"), new(true, "COM4", "manual", "115200", "crlf") } };
        saved.RestoreScannerIds(original);
        saved.AlignComRows(original);
        saved.AlignComRows(original);
        var paused = saved.PausedReaders(original)!;
        var inputs = new StationInputs(saved, true);
        var mqtt = CollectorBinding.ForStation(original, null, inputs, true, saved.ScannerIds);
        static string[] Describe(IEnumerable<ScannerProfile> rows) => rows.Select(p =>
            $"{p.DeviceId}/{p.Host}/{p.BaudRate}/{p.Framing}/{p.Role}").ToArray();
        var readers = Describe(inputs.Config.ScannerProfiles);
        if (saved.Com.Count != 3 || saved.Com[2].Enabled || readers.Length != 2 ||
            readers[0] != "existing-3/COM3/115200/lf/top" || !readers[1].EndsWith("/COM4/115200/crlf/manual") ||
            !Describe(paused).SequenceEqual(readers) || !Describe(mqtt.ScannerProfiles).SequenceEqual(readers))
            throw new InvalidOperationException("COM display, readers and dual MQTT inventory differ");
        saved.Destination = "mqtt";
        saved.MqttTestMode = null;
        saved.AlignComRows(original);
        if (saved.Com.Count != 3 || saved.Com.Single(p => p.Address == "COM4").Enabled ||
            !saved.Com.Where(p => p.Enabled).Select(p => p.Address).SequenceEqual(new[] { "COM3", "COM5" }) ||
            saved.Com[0].Rate != "9600")
            throw new InvalidOperationException("MQTT-only selection leaked station readers");
    }

    private static void CheckScannerHistory()
    {
        var original = new CollectorOptions { Edge = new EdgeOptions { PrimaryTcpEnabled = false } };
        var choices = new StationChoices { Source = "COM", MqttTestMode = true,
            Com = new() { new(true, "COM3", "manual", "115200", "lf"), new(true, "COM4", "top", "9600", "lf") } };
        var rows = new StationInputs(choices, false, forMqtt: true).Config.ScannerProfiles;
        var previous = CollectorBinding.ForMqtt(original, rows, false);
        choices.RestoreScannerIds(original);
        var reduced = CollectorBinding.ForMqtt(previous, rows.Skip(1).ToList(), false, choices.ScannerIds);
        var restored = UnifiedDeviceModel.Clone(choices).ScannerIds;
        rows[0].Role = "bottom";
        rows[1].Role = "manual";
        var added = UnifiedDeviceModel.Clone(rows[0]);
        added.Host = "COM5";
        var result = CollectorBinding.ForMqtt(reduced, new[] { added, rows[1], rows[0] }, false, restored);
        string Id(string host) => result.ScannerProfiles.Single(p => p.Host == host).DeviceId;
        if (Id("COM3") != "scanner-1" || Id("COM4") != "scanner-2" || Id("COM5") != "scanner-3" ||
            restored.Count != 3 || result.SmtStationPage != "" || result.SyncEnabled)
            throw new InvalidOperationException("SODA scanner bindings changed after editing the active readers");
        var listener = new ScannerProfile { Transport = "tcp-listen", Host = "0.0.0.0", Port = 5555, ExpectedPeerIp = "192.0.2.1" };
        var other = UnifiedDeviceModel.Clone(listener);
        other.ExpectedPeerIp = "192.0.2.2";
        if (CollectorBinding.SameEndpoint(listener, other))
            throw new InvalidOperationException("Listener reused the previous peer identity");
        added.DeviceId = Id("COM3");
        try { CollectorBinding.RememberIds(restored, new[] { added }); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Conflicting device binding accepted");
    }

    public static async Task RunAsync()
    {
        CheckScannerHistory();
        CheckStationReaderSelection();
        await CheckSources();
        var devices = SmtIniImporter.Parse("[serial]\nports=COM3:上掃,COM4:下掃\nbaudrate=115200\ndedup_ms=1000").Configuration;
        var original = new CollectorOptions { CollectorId = "SMT-TEST" };
        var preview = SmtStationDialog.Prepare(original, 1, Page, devices);
        preview.Edge!.Devices.Add(new EdgeScannerProfile
        {
            DeviceId = "scanner-1", Kind = "hid", Endpoint = @"\\?\HID#private-test-endpoint", Framing = "enter"
        });
        preview.Edge.Devices.Add(new EdgeScannerProfile { DeviceId = "remote", Kind = "hid", Endpoint = @"\\?\ROOT#test", Framing = "enter" });
        var production = SmtStationDialog.Prepare(preview, 2, Page, null);
        var usbOnly = UnifiedDeviceModel.Clone(preview);
        usbOnly.ScannerProfiles.Clear();
        usbOnly.Edge!.PrimaryTcpEnabled = false;
        SmtStationDialog.Prepare(usbOnly, 1, Page, null);
        try
        {
            SmtStationDialog.Prepare(usbOnly, 2, Page, null);
            throw new InvalidOperationException("USB-only production station accepted");
        }
        catch (ArgumentException) { }
        if (original.ScannerProfiles.Count != 0 || preview.Edge?.TestMode != true ||
            production.Edge?.TestMode != false || production.CollectorId != original.CollectorId ||
            production.DedupWindowMs != 1000 || production.ScannerProfiles.Count != 2 ||
            UnifiedDeviceModel.Clone(production).SmtStationPage != Page ||
            SmtStationDialog.Prepare(production, 0, "", null).SmtStationPage != "")
            throw new InvalidOperationException("SMT station import, mode isolation or settings round-trip failed");
        foreach (string invalid in new[] { "file:///smt_station_collector.html", Page + "?token=secret",
            Origin + "/api/smt_station_pass.php", Page + "#fragment" })
        {
            try { SmtStationServer.ValidatePage(invalid); throw new InvalidOperationException("Invalid page accepted"); }
            catch (ArgumentException) { }
        }

        var directory = Directory.CreateTempSubdirectory("smt-station-");
        try
        {
            using var store = new ScanStore(Path.Combine(directory.FullName, "test.sqlite3"), 1000, "NOREAD");
            foreach (var cfg in new[] { preview, production })
                await CheckSession(cfg.ToCore(), store);
            const string scanner = @"\\?\HID#VID_27DD&PID_0104#private-test-endpoint";
            var usb = new UsbStation(Page, "scanner-1", scanner, "enter", true);
            var saved = new StationChoices { Url = Page, UsbEndpoint = scanner, UsbRole = "bottom" };
            if (saved.ResumeMes) throw new Exception("Legacy settings must not start a production station");
            saved.Destination = "mes";
            saved.MqttTestMode = false;
            var restored = UnifiedDeviceModel.Clone(saved);
            if (!restored.ResumeMes || restored.MqttTestMode != false || restored.RestoreUsb(original, new[] { scanner }).Role != "bottom")
                throw new Exception("Station startup selection did not round-trip");
            try
            {
                restored.RestoreUsb(original, new[] { scanner + "-other" });
                throw new Exception("Resumed USB with a different scanner");
            }
            catch (InvalidOperationException) { }
            saved.AutoOpen = false;
            if (saved.ResumeMes) throw new Exception("Station opt-out ignored");
            saved.AutoOpen = true;
            saved.Destination = "mqtt";
            if (saved.ResumeMes) throw new Exception("MQTT is not MES");
            if (saved.ResumeOnLaunch) throw new Exception("Legacy MQTT draft cannot auto-send");
            saved.AutoCollect = true;
            if (!saved.ResumeOnLaunch) throw new Exception("Confirmed MQTT settings must resume");
            saved.Destination = "preview";
            if (!saved.ResumeOnLaunch || saved.RestoreUsb(original, new[] { scanner }).Production)
                throw new Exception("Preview must not resume as production");
            var current = UnifiedDeviceModel.Clone(preview);
            current.Edge!.Devices.Clear();
            current.Edge.Devices.Add(new EdgeScannerProfile { DeviceId = "LINE-A", Endpoint = scanner, Framing = "tab" });
            var reuse = CollectorBinding.Usb(current, scanner, "bottom", "enter");
            var mqtt = CollectorBinding.ForMqtt(current, new[] { reuse }, true);
            if (reuse.DeviceId != "LINE-A" || mqtt.Edge!.Devices.Single().Framing != "enter" ||
                mqtt.Edge.Devices.Single().Role != "bottom" || mqtt.ScannerProfiles.Count != 2 ||
                !mqtt.Edge.TestMode || mqtt.SyncEnabled || mqtt.SmtStationPage != "" ||
                current.Edge.Devices.Single().Framing != "tab" || current.SmtStationPage != Page)
                throw new InvalidOperationException("MQTT binding lost identity or leaked into Web API settings");
            var only = CollectorBinding.ForMqtt(current, new[] { reuse }, false);
            if (only.ScannerProfiles.Count != 0 || only.Edge!.Devices.Count != 1)
                throw new InvalidOperationException("Single USB selection failed");
            current.Edge.MqttEnabled = current.Edge.ManagedMqtt = true;
            current.Edge.MqttHost = "broker.example.invalid";
            current.Edge.MqttUsername = "test";
            var dualUsb = usb with { Id = "LINE-A", Production = false };
            var binding = CollectorBinding.ForStation(current, dualUsb, null, true);
            if (binding.Edge.Devices.Single().DeviceId != dualUsb.Id || binding.ScannerProfiles.Count != 0)
                throw new InvalidOperationException("Dual USB identity lost");
            _ = new SmtStationServer(dualUsb, store, true);
            bool rejected = false;
            try { CollectorBinding.ForStation(current, dualUsb, null, false); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected) throw new InvalidOperationException("Silent change in MQTT environment");
            var fresh = new StationChoices { Source = "COM", Url = "", Com = new() { new(true,"COM6","manual","9600","lf") } };
            var selected = new StationInputs(fresh, false, forMqtt: true).Config.ScannerProfiles;
            var newCom = CollectorBinding.ForMqtt(current, selected, true);
            if (newCom.ScannerProfiles.Single().Host != "COM6" || newCom.Edge!.Devices.Single().DeviceId != "LINE-A")
                throw new InvalidOperationException("MQTT COM selection did not respect checked rows");
            var ignored = new[] { @"\\?\ROOT#test", @"\\?\HID#VID_046D&PID_C548#test", @"\\?\HID#other" };
            if (UsbStation.UniqueScanner(ignored) != null || UsbStation.UniqueScanner(ignored.Append(scanner)) != scanner ||
                UsbStation.UniqueScanner(new[] { scanner, scanner + "-2" }) != null)
                throw new InvalidOperationException("Ambiguous or non-scanner USB auto-selection");
            foreach (string? bad in ignored.Append<string?>(null))
            {
                try
                {
                    _ = new SmtStationServer(usb with { Endpoint = bad }, store);
                    throw new InvalidOperationException("Untrusted USB endpoint accepted");
                }
                catch (ArgumentException) { }
            }
            await CheckSession(production.ToCore(), store, usb);
        }
        finally { directory.Delete(true); }
    }

    private static async Task CheckSources()
    {
        var com3 = new StationRow(true, "COM3", "bottom", "115200", "lf");
        var com4 = new StationRow(true, "COM4", "top", "9600", "crlf");
        var options = new StationChoices { Url = Page, Source = "COM", Com = new() { com3, com4 } };
        await VerifySelection(new StationInputs(options, true), new[] { "下掃", "上掃" });
        options.Com = new() { com3 with { Enabled = false }, com4 with { Role = "manual" } };
        await VerifySelection(new StationInputs(options, false), new[] { "一般" });
        foreach (var role in new[] { "top", "bottom", "manual" })
        {
            options.Com = new() { com3 with { Role = role } };
            var single = new StationInputs(options, true);
            if (single.Config.ScannerProfiles.Single().Role != role) throw new InvalidOperationException("Single role lost");
        }
        options.Com = new() { com3 with { Role = "top" }, com4 };
        _ = new StationInputs(options, true);
        foreach (var invalid in new[] { new[] { com3, com3 }, new[] { com4 with { Enabled = false } } })
        {
            options.Com = invalid.ToList();
            try { _ = new StationInputs(options, true); throw new InvalidOperationException("Invalid COM selection"); }
            catch (ArgumentException) { }
        }

        options.Source = "Network";
        using var remote = new TcpListener(IPAddress.Loopback, 0);
        remote.Start();
        using var local = new TcpListener(IPAddress.Loopback, 0);
        local.Start();
        int listenPort = ((IPEndPoint)local.LocalEndpoint).Port;
        local.Stop();
        options.Network = new()
        {
            new(true, "127.0.0.1", "manual", ((IPEndPoint)remote.LocalEndpoint).Port.ToString(), "lf"),
            new(true, "127.0.0.1", "bottom", listenPort.ToString(), "crlf", true, "127.0.0.1")
        };
        var restored = UnifiedDeviceModel.Clone(options);
        await VerifySelection(new StationInputs(restored, true), new[] { "一般", "下掃" }, remote);
        options.Network.RemoveAt(0);
        options.Network[0] = options.Network[0] with { Peer = "" };
        try { _ = new StationInputs(options, true); throw new InvalidOperationException("Unrestricted listener"); }
        catch (ArgumentException) { }
    }

    private static async Task VerifySelection(StationInputs inputs, string[] directions, TcpListener? remote = null)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        const string staff = "00123";
        using var store = ScanStore.Preview(1500, staff);
        static string? Operator(string payload) =>
            JsonSerializer.Deserialize<JsonElement>(payload).GetProperty("scan").GetProperty("operator_id").GetString();
        var profiles = inputs.Config.ScannerProfiles;
        if (profiles.Count != directions.Length || inputs.Config.SyncEnabled || inputs.Config.Edge.MqttEnabled)
            throw new InvalidOperationException("Station source isolation failed");
        var original = new CollectorOptions {
            CollectorId = "station-test", ScannerProfiles = UnifiedDeviceModel.Clone(profiles),
            Edge = new EdgeOptions { PrimaryTcpEnabled = false, MqttEnabled = true, ManagedMqtt = true,
                MqttHost = "broker.example.invalid", MqttUsername = "test" }
        };
        original.ScannerProfiles[0].DeviceId = "existing-scanner";
        var mqtt = CollectorBinding.ForStation(original, null, inputs, true);
        if (profiles[0].DeviceId != "existing-scanner" || mqtt.SyncEnabled || !mqtt.Edge.IsManaged ||
            !mqtt.Edge.TestMode || inputs.Config.Edge.MqttEnabled)
            throw new InvalidOperationException("Dual station must reuse MQTT identity without separate readers");
        var installation = Guid.NewGuid().ToString("D");
        var inventory = JsonSerializer.Deserialize<JsonElement>(ManagedProtocol.Inventory(mqtt, installation));
        if (inventory.GetProperty("installation_id").GetString() != installation ||
            inventory.GetProperty("environment").GetString() != "test" ||
            !inventory.GetProperty("devices").EnumerateArray().Select(d => d.GetProperty("device_id").GetString())
                .SequenceEqual(profiles.Select(p => p.DeviceId)))
            throw new InvalidOperationException("SODA binding identity differs from the active readers");
        // On the network path exercise the actual publisher and scanner together.
        // COM cases exercise the managed SODA outbox without credentials or a live broker.
        var received = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var broker = remote == null ? null : CreateBroker(mqtt, received);
        if (broker != null) await broker.StartAsync();
        var server = new SmtStationServer(inputs, store, mqtt.Edge.TestMode);
        var token = stop.Token;
        var worker = remote == null ? server.RunAsync(token, 0) :
            StationRuntime.RunSessionAsync(server, inputs, mqtt, store, token, 0);
        try
        {
            while (!server.IsReady)
            {
                if (worker.IsCompleted) await worker;
                await Task.Delay(10, token);
            }
            using var outbound = remote == null ? null : await remote.AcceptTcpClientAsync(token);
            using var inbound = new TcpClient();
            if (remote != null)
            {
                while (true)
                {
                    try { await inbound.ConnectAsync(IPAddress.Loopback, profiles[1].Port, token); break; }
                    catch (SocketException) { await Task.Delay(20, token); }
                }
                while (!profiles.All(p => store.StationConnected(p.DeviceId))) await Task.Delay(20, token);
            }
            else store.SetDeviceState(profiles[0].DeviceId, "connected");
            using var client = new ClientWebSocket();
            client.Options.Proxy = null;
            client.Options.SetRequestHeader("Origin", Origin);
            client.Options.AddSubProtocol(new Uri(server.LaunchUrl).Fragment["#collector=".Length..]);
            await client.ConnectAsync(new Uri($"ws://127.0.0.1:{server.BoundPort}/collector"), token);
            async Task<JsonElement> Read()
            {
                var buffer = new byte[4096];
                var part = await client.ReceiveAsync(buffer.AsMemory(), token);
                return JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, part.Count));
            }
            var hello = await Read();
            var status = await Read();
            if (hello.GetProperty("mode").GetString() != (inputs.Production ? "mes" : "preview") ||
                hello.GetProperty("mqttEnvironment").GetString() != "test" ||
                hello.GetProperty("operator_id").GetString() != staff || server.LaunchUrl.Contains(staff) ||
                hello.GetProperty("autoStart").GetBoolean() != inputs.Production ||
                hello.GetProperty("operatorStart").GetBoolean() != inputs.Production ||
                !status.GetProperty("any_connected").GetBoolean() || status.GetProperty("ports").GetArrayLength() != profiles.Count)
                throw new InvalidOperationException("Active input count or mode incorrect");
            for (int i = 0; i < profiles.Count; i++)
            {
                var p = profiles[i];
                if (remote == null) store.Save("UNEXPECTED"u8.ToArray(), p.DeviceId, "127.0.0.2:1234");
                if (remote == null) store.Save("GOOD"u8.ToArray(), p.DeviceId, "serial:" + p.Host);
                else await (i == 0 ? outbound! : inbound).GetStream().WriteAsync(i == 0 ? "GOOD\n"u8.ToArray() : "GOOD\r\n"u8.ToArray(), token);
                JsonElement scan;
                do { scan = await Read(); } while (scan.GetProperty("type").GetString() == "status");
                if (scan.GetProperty("direction").GetString() != directions[i] || scan.GetProperty("code").GetString() != "GOOD" ||
                    (remote == null && scan.GetProperty("port").GetString() != p.Host))
                    throw new InvalidOperationException("Wrong source or direction");
                var id = scan.GetProperty("id").GetString();
                if (remote != null)
                {
                    while (store.MqttCounts().Pending > 0) await Task.Delay(20, token);
                    if (!received.TryDequeue(out var payload) || !payload.Contains(id!) || !payload.Contains("GOOD") || Operator(payload) != staff ||
                        !received.IsEmpty || store.MqttCounts().Delivered != i + 1)
                        throw new InvalidOperationException("WebSocket and MQTT received different events");
                }
                else
                {
                    store.PrepareManagedDeliveries(mqtt, installation);
                    var delivery = store.DueManagedDeliveries().Single(x => x.EventId == id);
                    if (!delivery.Payload.Contains("GOOD") || Operator(delivery.Payload) != staff || store.PrepareManagedDeliveries(mqtt, installation) != 0)
                        throw new InvalidOperationException("MES and SODA must use the same scan exactly once");
                }
            }
            await client.CloseAsync(WebSocketCloseStatus.NormalClosure, "", token);
            if (outbound != null)
            {
                await outbound.GetStream().WriteAsync("AFTER-CLOSE\n"u8.ToArray(), token);
                while (store.MqttCounts().Delivered < profiles.Count + 1) await Task.Delay(20, token);
                if (!received.Single().Contains("AFTER-CLOSE") || Operator(received.Single()) != staff) throw new InvalidOperationException("MQTT stopped with the page");
            }
        }
        finally
        {
            stop.Cancel();
            try { await worker; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            if (broker != null) await broker.StopAsync();
        }
    }

    private static MqttServer CreateBroker(Settings mqtt, System.Collections.Concurrent.ConcurrentQueue<string> received)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var edge = mqtt.Edge;
        edge.MqttHost = "127.0.0.1";
        edge.MqttPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        edge.ManagedMqtt = edge.MqttTls = false;
        edge.MqttUsername = "";
        var server = new MqttFactory().CreateMqttServer(new MqttServerOptionsBuilder()
            .WithDefaultEndpoint().WithDefaultEndpointBoundIPAddress(IPAddress.Loopback)
            .WithDefaultEndpointBoundIPV6Address(IPAddress.IPv6None)
            .WithDefaultEndpointPort(edge.MqttPort).Build());
        server.InterceptingPublishAsync += args =>
        {
            if (args.ApplicationMessage.Topic.EndsWith("/scan", StringComparison.Ordinal))
                received.Enqueue(args.ApplicationMessage.ConvertPayloadToString());
            return Task.CompletedTask;
        };
        return server;
    }

    private static async Task CheckSession(Settings cfg, ScanStore store, UsbStation? usb = null)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = stop.Token;
        var server = usb == null ? new SmtStationServer(Page, cfg, store) : new SmtStationServer(usb, store);
        string protocol = new Uri(server.LaunchUrl).Fragment["#collector=".Length..];
        var worker = server.RunAsync(token, 0);
        try
        {
            while (!server.IsReady)
            {
                if (worker.IsCompleted) await worker;
                await Task.Delay(10, token);
            }
            var endpoint = new Uri($"ws://127.0.0.1:{server.BoundPort}/collector");
            async Task Denied(string origin, string key)
            {
                using var bad = new ClientWebSocket();
                bad.Options.Proxy = null;
                bad.Options.SetRequestHeader("Origin", origin);
                bad.Options.AddSubProtocol(key);
                try { await bad.ConnectAsync(endpoint, token); }
                catch (WebSocketException) { return; }
                throw new InvalidOperationException("Unauthorized or second tab accepted");
            }
            await Denied("http://unexpected.invalid", protocol);
            await Denied(Origin, "smt.badkey");
            store.Save("OLD"u8.ToArray(), "SMT-COM3-UPPER", "serial:COM3");
            store.SetDeviceState("SMT-COM3-UPPER", "connected");
            using var client = new ClientWebSocket();
            client.Options.Proxy = null;
            client.Options.SetRequestHeader("Origin", Origin);
            client.Options.AddSubProtocol(protocol);
            await client.ConnectAsync(endpoint, token);
            async Task<JsonElement> Read()
            {
                var buffer = new byte[4096];
                int offset = 0;
                while (true)
                {
                    var part = await client.ReceiveAsync(buffer.AsMemory(offset), token);
                    offset += part.Count;
                    if (part.EndOfMessage) return JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, offset));
                }
            }
            var hello = await Read();
            var status = await Read();
            if (hello.GetProperty("mode").GetString() != (cfg.Edge.TestMode ? "preview" : "mes") ||
                hello.GetProperty("operatorStart").GetBoolean() != (usb != null) ||
                status.GetProperty("any_connected").GetBoolean() != (usb == null) ||
                status.GetRawText().Contains("private-test-endpoint") || status.GetRawText().Contains("remote") ||
                server.Preview("INVALID") ||
                status.GetRawText().Contains("USB scanner-1") != (cfg.Edge.TestMode || usb != null))
                throw new InvalidOperationException("Wrong station mode or device status");
            await Denied(Origin, protocol);
            store.Save("UNRELATED"u8.ToArray(), "SMT-COM3-UPPER", "peer:1234");
            store.Save("UNPAIRED"u8.ToArray(), "scanner-1", "other-endpoint");
            store.Save("VIRTUAL"u8.ToArray(), "remote", @"\\?\ROOT#test");
            store.Save("USB-TEST"u8.ToArray(), "scanner-1", @"\\?\HID#private-test-endpoint");
            store.Save("FIRST"u8.ToArray(), "SMT-COM3-UPPER", "serial:COM3");
            store.Save("SECOND"u8.ToArray(), "SMT-COM4-LOWER", "serial:COM4");
            store.Save("NOREAD"u8.ToArray(), "SMT-COM4-LOWER", "serial:COM4");
            var expected = new List<string> { "FIRST", "SECOND", "NOREAD" };
            if (cfg.Edge.TestMode) expected.Insert(0, "USB-TEST");
            if (usb != null)
            {
                store.Save("OTHER-SCANNER"u8.ToArray(), usb.Id, usb.Endpoint + "-2");
                store.Save("WRONG-ID"u8.ToArray(), "scanner-2", usb.Endpoint!);
                store.Save("USB-TEST"u8.ToArray(), usb.Id, usb.Endpoint!);
                expected = new List<string> { "USB-TEST" };
            }
            foreach (string code in expected)
            {
                JsonElement scan;
                do { scan = await Read(); } while (scan.GetProperty("type").GetString() == "status");
                if (scan.GetProperty("code").GetString() != code ||
                    scan.GetProperty("direction").GetString() != (code == "USB-TEST" ? "一般" : code == "FIRST" ? "上掃" : "下掃") ||
                    (code == "USB-TEST" && scan.GetProperty("port").GetString() != "USB scanner-1") ||
                    scan.GetRawText().Contains("private-test-endpoint") ||
                    scan.GetProperty("noRead").GetBoolean() != (code == "NOREAD"))
                    throw new InvalidOperationException("Wrong station cursor, source or direction");
            }
            await client.CloseAsync(WebSocketCloseStatus.NormalClosure, "", token);
        }
        finally
        {
            stop.Cancel();
            try { await worker; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
