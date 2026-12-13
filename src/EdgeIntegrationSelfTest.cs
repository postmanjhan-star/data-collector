using System.Text.Json;

namespace HF811Collector;

public static class EdgeIntegrationSelfTest
{
    static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    static void VerifyManagedDeviceLimit()
    {
        var cfg = new Settings
        {
            Edge = new EdgeOptions
            {
                MqttEnabled = true, ManagedMqtt = true, MqttHost = "broker.example",
                MqttUsername = "test-collector"
            }
        };
        for (int i = 1; i <= 32; ++i)
            cfg.Edge.Devices.Add(new EdgeScannerProfile { DeviceId = $"USB-{i}", Endpoint = $"hid-{i}", Framing = "enter" });

        void CheckCount(int expected)
        {
            cfg.Edge.Validate(cfg);
            using var inventory = JsonDocument.Parse(ManagedProtocol.Inventory(cfg, Guid.NewGuid().ToString("D")));
            Require(inventory.RootElement.GetProperty("devices").GetArrayLength() == expected,
                $"Expected {expected} active devices in managed inventory");
        }

        CheckCount(33); // 32 HID + default primary TCP
        cfg.Edge.PrimaryTcpEnabled = false;
        CheckCount(32);
        cfg.Edge.PrimaryTcpEnabled = true;
        cfg.ScannerProfiles.Add(new ScannerProfile { DeviceId = "TOP", Transport = "serial", Host = "COM3" });
        CheckCount(33); // profile replaces, rather than adds to, primary TCP
        cfg.ScannerProfiles.Add(new ScannerProfile { DeviceId = "BOTTOM", Transport = "serial", Host = "COM4" });
        bool rejected = false;
        try { cfg.Edge.Validate(cfg); } catch (ArgumentException) { rejected = true; }
        Require(rejected, "SODA v3 must reject a combined inventory of 34 devices");
        cfg.Edge.ManagedMqtt = false;
        cfg.Edge.Validate(cfg); // Do not impose the SODA v3 limit on independent deployments.
    }

    public static void Run()
    {
        VerifyManagedDeviceLimit();
        var old = JsonSerializer.Deserialize<Settings>("{}")!;
        Require(!old.UsesEdge, "Legacy JSON must retain legacy database and transport");
        var cfg = JsonSerializer.Deserialize<Settings>("""{"Edge":{"TestMode":true}}""")!;
        Require(cfg.UsesEdge && cfg.Edge.TestMode, "Existing Edge JSON must remain isolated");
        cfg.Edge.MqttEnabled = true;
        cfg.Edge.ManagedMqtt = true;
        cfg.Edge.MqttHost = "broker.example";
        cfg.Edge.MqttUsername = "test-collector";
        cfg.ScannerProfiles.Add(new ScannerProfile { DeviceId = "TOP", Host = "127.0.0.1", Port = 55256 });
        cfg.Edge.Devices.Add(new EdgeScannerProfile { Kind = "hid", Endpoint = "selected-hid", DeviceId = "USB", Framing = "enter" });
        cfg.Edge.Validate(cfg);
        using (var inv = JsonDocument.Parse(ManagedProtocol.Inventory(cfg, Guid.NewGuid().ToString("D"))))
        {
            var ids = inv.RootElement.GetProperty("devices").EnumerateArray().Select(d => d.GetProperty("device_id").GetString()).ToArray();
            Require(ids.SequenceEqual(new[] { "TOP", "USB" }), "Combined profile/HID inventory must include all active devices exactly once");
        }
        cfg.Edge.MqttTls = false;
        bool rejected = false;
        try { cfg.Edge.Validate(cfg); } catch (ArgumentException) { rejected = true; }
        Require(rejected, "Managed MQTT must require TLS");
        cfg.Edge.MqttTls = true;
        cfg.Edge.Devices[0].DeviceId = "TOP";
        rejected = false;
        try { cfg.Edge.Validate(cfg); } catch (ArgumentException) { rejected = true; }
        Require(rejected, "Duplicate device IDs must fail before runtime");
        cfg.Edge.Devices[0].DeviceId = "USB";
        cfg.Edge.TestMode = false;
        rejected = false;
        try { cfg.Edge.Validate(cfg); } catch (ArgumentException) { rejected = true; }
        Require(rejected, "Production mode must reject simulator endpoint");
        cfg.Edge.TestMode = true;
        cfg.SyncEnabled = true;
        string dir = Path.Combine(Path.GetTempPath(), "edge-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string legacy = Path.Combine(dir, "scans.sqlite3");
            cfg.DatabasePath = legacy;
            EdgeRuntime.Prepare(cfg);
            Require(!cfg.SyncEnabled && cfg.DatabasePath == EdgeRuntime.DatabaseFor(legacy,true,true), "Test mode cannot send legacy HTTP and must isolate SQLite");
            using (var store = new ScanStore(cfg.DatabasePath,0,"NOREAD"))
            {
                store.Save("TEST"u8.ToArray(),"TOP","test");
                store.MarkMqttDelivered(store.PendingMqttBatch(1).Single().EventId);
                Require(store.MqttCounts().Delivered == 1, "Application ACK persisted");
                Require(store.ClearScanHistory() == 1, "Clear test store");
                Require(store.MqttCounts() == (0L,0L), "Clear must also clear MQTT confirmations");
                store.Save("NEW"u8.ToArray(),"USB","test");
                Require(store.MqttCounts() == (1L,0L), "New event after clear must be pending");
            }
            var roundtrip = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(cfg))!;
            Require(roundtrip.UsesEdge && roundtrip.Edge.IsManaged && roundtrip.ScannerProfiles.Count==1, "Configuration roundtrip must preserve both profiles");
        }
        finally { Directory.Delete(dir,true); }
        Console.WriteLine("EDGE INTEGRATION SELFTEST PASS: compatibility, combined inventory, TLS guard, simulator guard, isolated storage and maintenance");
    }
}
