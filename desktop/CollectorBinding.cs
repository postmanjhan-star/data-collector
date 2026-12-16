using HF811Collector;

namespace HF811Collector.Desktop;

// Use the existing device identity whenever the endpoint matches. Never infer a
// device's identity from its role, its position in the grid or its COM number.
internal static class CollectorBinding
{
    internal static bool SameEndpoint(ScannerProfile a, ScannerProfile b) =>
        a.Transport == b.Transport && string.Equals(a.Host.Trim(), b.Host.Trim(), StringComparison.OrdinalIgnoreCase) &&
        (!a.Transport.StartsWith("tcp-", StringComparison.Ordinal) || a.Port == b.Port);

    internal static string NewId(IEnumerable<ScannerProfile> devices)
    {
        int n = 1;
        while (devices.Any(p => string.Equals(p.DeviceId.Trim(), $"scanner-{n}", StringComparison.OrdinalIgnoreCase))) n++;
        return $"scanner-{n}";
    }

    internal static ScannerProfile Usb(CollectorOptions original, string endpoint, string role, string framing)
    {
        if (!LocalScannerDiscovery.IsBarcodeScanner(endpoint) || framing is not ("enter" or "tab"))
            throw new ArgumentException("請先確認 USB 掃描器及尾碼。");
        var devices = UnifiedDeviceModel.Read(original);
        var result = new ScannerProfile { Host = endpoint, Role = role, Transport = "hid", Framing = framing };
        result.DeviceId = devices.FirstOrDefault(p => SameEndpoint(p, result))?.DeviceId ?? NewId(devices);
        return result;
    }

    internal static CollectorOptions ForMqtt(CollectorOptions original, IReadOnlyList<ScannerProfile> selected, bool keepOthers)
    {
        var existing = UnifiedDeviceModel.Read(original);
        var active = new List<ScannerProfile>();
        foreach (var input in selected)
        {
            var row = existing.FirstOrDefault(p => SameEndpoint(p, input));
            if (row == null)
            {
                row = UnifiedDeviceModel.Clone(input);
                row.DeviceId = NewId(existing.Concat(active));
            }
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
        return UnifiedDeviceModel.Apply(copy, active);
    }
}
