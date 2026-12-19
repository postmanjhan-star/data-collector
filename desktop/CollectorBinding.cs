using HF811Collector;

namespace HF811Collector.Desktop;

// Use the existing device identity whenever the endpoint matches. Never infer a
// device's identity from its role, its position in the grid or its COM number.
internal static class CollectorBinding
{
    // A listener shared by two different peers must not transfer a SODA station binding.
    // Exclude editable reader direction, framing, baud rate and grid position from the identity.
    private static string EndpointKey(ScannerProfile p)
    {
        static string Address(string value) => System.Net.IPAddress.TryParse(value.Trim(), out var ip)
            ? ip.ToString() : value.Trim().ToUpperInvariant();
        string port = p.Transport.StartsWith("tcp-", StringComparison.Ordinal) ? p.Port.ToString() : "";
        string peer = p.Transport == "tcp-listen" ? Address(p.ExpectedPeerIp) : "";
        return ManagedProtocol.Hash($"{p.Transport}\n{Address(p.Host)}\n{port}\n{peer}");
    }

    internal static bool SameEndpoint(ScannerProfile a, ScannerProfile b) => EndpointKey(a) == EndpointKey(b);

    private static string ResolveId(ScannerProfile input, IEnumerable<ScannerProfile> devices,
        Dictionary<string, string>? history)
    {
        var key = EndpointKey(input);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? current = null;
        foreach (var device in devices)
        {
            if (SameEndpoint(input, device)) current = device.DeviceId.Trim();
            else used.Add(device.DeviceId.Trim());
        }
        if (history != null)
        {
            foreach (var (endpoint, id) in history)
                if (endpoint != key) used.Add(id);
            if (history.TryGetValue(key, out var known))
            {
                if (current != null && known != current)
                    throw new InvalidOperationException("掃描器代號已變更，請先核對 SODA 設備綁定。");
                current = known;
            }
        }
        if (current != null)
        {
            if (used.Contains(current)) throw new InvalidOperationException($"設備代號 {current} 已對應其他端點，請先核對 SODA 綁定。");
            return current;
        }
        int n = 1;
        while (used.Contains($"scanner-{n}")) n++;
        return $"scanner-{n}";
    }

    internal static ScannerProfile Usb(CollectorOptions original, string endpoint, string role, string framing,
        Dictionary<string, string>? history = null)
    {
        if (!LocalScannerDiscovery.IsBarcodeScanner(endpoint) || framing is not ("enter" or "tab"))
            throw new ArgumentException("請先確認 USB 掃描器及尾碼。");
        var devices = UnifiedDeviceModel.Read(original);
        var result = new ScannerProfile { Host = endpoint, Role = role, Transport = "hid", Framing = framing };
        result.DeviceId = ResolveId(result, devices, history);
        return result;
    }

    internal static void RememberIds(Dictionary<string, string> history, IEnumerable<ScannerProfile> profiles)
    {
        foreach (var row in profiles)
        {
            string id = ResolveId(row, new[] { row }, history);
            history[EndpointKey(row)] = id;
        }
    }

    internal static CollectorOptions ForMqtt(CollectorOptions original, IReadOnlyList<ScannerProfile> selected,
        bool keepOthers, Dictionary<string, string>? history = null)
    {
        var existing = UnifiedDeviceModel.Read(original);
        var active = new List<ScannerProfile>();
        foreach (var input in selected)
        {
            var row = existing.FirstOrDefault(p => SameEndpoint(p, input));
            if (row == null)
            {
                row = UnifiedDeviceModel.Clone(input);
                row.DeviceId = ResolveId(row, existing.Concat(active), history);
            }
            row.DeviceId = row.DeviceId.Trim();
            row.Role = input.Role;
            row.Framing = input.Framing;
            if (row.Transport == "serial") row.BaudRate = input.BaudRate;
            if (row.Transport == "tcp-listen") row.ExpectedPeerIp = input.ExpectedPeerIp;
            active.Add(row);
        }
        if (keepOthers && original.ScannerProfiles.Count + (original.Edge?.Devices.Count ?? 0) > 0)
        {
            bool SameKind(ScannerProfile a, ScannerProfile b) => a.Transport == b.Transport ||
                (a.Transport.StartsWith("tcp-") && b.Transport.StartsWith("tcp-"));
            active.AddRange(existing.Where(old => !selected.Any(p => SameKind(p, old))));
        }
        var copy = UnifiedDeviceModel.Clone(original);
        copy.Edge ??= new EdgeOptions { TestMode = true };
        copy.SyncEnabled = false;
        copy.SmtStationPage = "";
        var result = UnifiedDeviceModel.Apply(copy, active);
        if (history != null)
        {
            // Keep retired IDs reserved even when only a subset of scanners is enabled.
            RememberIds(history, existing);
            RememberIds(history, active);
        }
        return result;
    }

    // Only project the active station devices into the MQTT inventory. Do not start a
    // second set of readers, change the background configuration or enable legacy HTTP.
    internal static Settings ForStation(CollectorOptions original, UsbStation? usb, StationInputs? inputs, bool test,
        Dictionary<string, string>? history = null)
    {
        if (original.Edge is not { MqttEnabled: true } edge || edge.TestMode != test)
            throw new InvalidOperationException("MQTT 未設定或收集環境已變更。請先核對 SODA 註冊及「掃描與傳送設定」。");
        if ((usb == null) == (inputs == null) || (usb != null && string.IsNullOrEmpty(usb.Endpoint)))
            throw new InvalidOperationException("同步收碼必須選擇實體掃描器。");
        var selected = inputs?.Config.ScannerProfiles ??
            new List<ScannerProfile> { Usb(original, usb!.Endpoint!, usb.Role, usb.Framing, history) };
        var cfg = ForMqtt(original, selected, false, history).ToCore();
        if (usb != null && cfg.Edge.Devices.Single().DeviceId != usb.Id)
            throw new InvalidOperationException("USB 設備代號已變更，請重新確認。");
        if (inputs != null)
        {
            // The WebSocket source filter and the scanner worker use the same persisted IDs.
            foreach (var p in selected)
                p.DeviceId = cfg.ScannerProfiles.Single(row => SameEndpoint(row, p)).DeviceId;
        }
        EdgeRuntime.Prepare(cfg);
        return cfg;
    }
}
