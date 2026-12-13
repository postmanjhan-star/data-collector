using HF811Collector;
using System.Text;
using System.Text.Json;

// Only synthetic test data can enter this fixture. No saved station settings or credentials.
const string id = "61e4037e-f4a3-46f7-8c5c-45b44c513ec3";
var cfg = new Settings
{
    CollectorId = "CI-EDGE-250",
    ScannerProfiles = new()
    {
        new() { DeviceId = "TOP", Host = "COM3", Transport = "serial", Role = "top" },
        new() { DeviceId = "BOTTOM", Host = "COM4", Transport = "serial", Role = "bottom" }
    },
    Edge = new EdgeOptions { TestMode = true, PrimaryTcpEnabled = false, MqttEnabled = true,
        ManagedMqtt = true, MqttTls = true, MqttHost = "broker.example", MqttUsername = "ci-user" }
};
cfg.Edge.Validate(cfg);
if (args.Length != 2 || args[0] is not ("export" or "verify")) throw new Exception("Expected export|verify and directory");
var folder = Directory.CreateDirectory(args[1]).FullName;
string path = Path.Combine(folder, "outbox.sqlite3");
bool export = args[0] == "export";
if (export != !File.Exists(path)) throw new InvalidOperationException("Unexpected outbox state");
if (export)
{
    using var first = new ScanStore(path, 60000, "NOREAD");
    foreach (var (index, code) in new[] { (0, "CI-PCB001"), (0, "CI-PCB001"), (1, "CI-PCB001"), (1, "NOREAD") })
    {
        var device = cfg.ScannerProfiles[index];
        first.Save(Encoding.UTF8.GetBytes(code), device.DeviceId, "serial:" + device.Host);
    }
}
using (var store = new ScanStore(path, 60000, "NOREAD"))
{
    var pending = store.PendingMqttBatch(10);
    if (pending.Count != 4 || pending.Select(s => s.EventId).Distinct().Count() != 4 ||
        !pending.Select(s => s.IsDuplicate).SequenceEqual(new[] { false, true, false, false }) ||
        !pending.Select(s => s.IsNoRead).SequenceEqual(new[] { false, false, false, true }))
        throw new InvalidDataException("Unexpected event identity or classification");
    if (export)
    {
        File.WriteAllText(Path.Combine(folder,"inventory.json"), ManagedProtocol.Inventory(cfg, id));
        for (int i = 0; i < pending.Count; i++)
            File.WriteAllText(Path.Combine(folder, $"scan-{i+1}.json"), ManagedProtocol.Scan(cfg, id, pending[i]));
        Console.WriteLine("EXPORT PASS - four durable events and two serial profiles");
        return;
    }
    foreach (var (scan, index) in pending.Select((scan, i) => (scan, i + 1)))
    {
        var wire = ManagedProtocol.Scan(cfg, id, scan);
        if (wire != File.ReadAllText(Path.Combine(folder, $"scan-{index}.json"))) throw new Exception("Payload drift");
        var ack = File.ReadAllText(Path.Combine("tests", "EdgeWire", $"ack-{index}.json"));
        var replay = File.ReadAllText(Path.Combine("tests", "EdgeWire", $"duplicate-{index}.json"));
        var digest = ManagedProtocol.Hash(wire);
        if (ack == replay || !ManagedProtocol.MatchesAck(replay, id, "test", scan.EventId, digest))
            throw new Exception($"Missing SODA replay acknowledgement #{index}");
        if (!ManagedProtocol.MatchesAck(ack, id, "test", scan.EventId, digest) ||
            ManagedProtocol.MatchesAck(ack, id, "production", scan.EventId, digest) ||
            ManagedProtocol.MatchesAck(ack, id, "test", scan.EventId, ManagedProtocol.Hash(wire + " ")) ||
            ManagedProtocol.MatchesAck(ack, id, "test", Guid.NewGuid().ToString("D"), digest))
            throw new Exception($"Receipt mismatch #{index}");
        store.MarkMqttDelivered(scan.EventId);
        Console.WriteLine($"SODA ACK verified #{index} {scan.DeviceId} {scan.EventId}");
    }
}
using var reopened = new ScanStore(path, 60000, "NOREAD");
if (reopened.MqttCounts() != (0L,4L)) throw new Exception("Receipt did not persist");
Console.WriteLine("INTEGRATION PASS - 4 SODA receipts, 0 pending after restart, wrong environment, event ID and digest rejected");
