using HF811Collector;

namespace HF811Collector.Desktop;

internal sealed record UsbStation(string Url, string Id, string? Endpoint, string Framing, bool Production, string Role = "manual")
{
    internal static string? UniqueScanner(IEnumerable<string> paths)
    {
        var matches = paths.Where(LocalScannerDiscovery.IsBarcodeScanner).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    internal static UsbStation Preview(CollectorOptions cfg, string requested)
    {
        if (cfg.Edge?.TestMode != true || string.IsNullOrEmpty(cfg.SmtStationPage))
            throw new InvalidOperationException("請先設定 SMT 中間站網址，並使用測試模式。");
        var device = cfg.Edge.Devices.FirstOrDefault(d => d.Kind == "hid" && d.DeviceId == requested)
            ?? throw new InvalidOperationException("找不到已設定的 USB 掃描器。");
        var candidates = RawKeyboardWindow.ListKeyboards().Where(LocalScannerDiscovery.IsBarcodeScanner).ToList();
        string? selected = candidates.FirstOrDefault(p => p.Equals(device.Endpoint, StringComparison.OrdinalIgnoreCase));
        if (selected == null && device.Endpoint.StartsWith(@"\\?\ROOT#", StringComparison.OrdinalIgnoreCase))
            selected = UniqueScanner(candidates);
        return new(cfg.SmtStationPage, device.DeviceId, selected, device.Framing, false);
    }
}

internal static class StationRuntime
{
    internal static async Task RunSessionAsync(SmtStationServer server, StationInputs? inputs, Settings? mqtt,
        ScanStore store, CancellationToken stop, int port = SmtStationServer.Port)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop);
        // StationInputs or RawKeyboardWindow owns the scanner. MQTT consumes the same SQLite rows.
        var station = inputs?.RunAsync(server, store, linked.Token, port) ?? server.RunAsync(linked.Token, port);
        if (mqtt == null) { await station; return; }
        var sender = MqttTransport.RunAsync(mqtt, store, linked.Token);
        try { await Task.WhenAny(station, sender); }
        finally
        {
            linked.Cancel();
            await Task.WhenAll(station, sender);
        }
    }
}
