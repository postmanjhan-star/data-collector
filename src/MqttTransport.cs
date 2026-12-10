using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace HF811Collector;

public static class MqttSecrets
{
    static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HF811Collector");
    static string LegacyFileName(string? dir = null) => Path.Combine(dir ?? DefaultDir, "mqtt-password.dpapi");
    static string EnvFileName(string environment, string? dir = null)
    {
        string normalized = environment is "test" or "production" ? environment : throw new ArgumentException("Unknown MQTT environment", nameof(environment));
        return Path.Combine(dir ?? DefaultDir, $"mqtt-password-{normalized}.dpapi");
    }

    public static bool HasPassword => File.Exists(LegacyFileName()) || File.Exists(EnvFileName("test")) || File.Exists(EnvFileName("production"));

    public static bool HasPasswordForEnvironment(string environment, string? dir = null) =>
        File.Exists(EnvFileName(environment, dir));

    public static void SaveForEnvironment(string environment, string value, string? dir = null)
    {
        string target = EnvFileName(environment, dir);
        SaveToPath(target, value);
    }

    public static string ReadForEnvironment(string environment, string? dir = null)
    {
        string scoped = EnvFileName(environment, dir);
        if (File.Exists(scoped)) return ReadFromPath(scoped);
        return ""; // Never use an unscoped legacy credential in either environment.
    }

    static string EnvironmentFor(EdgeOptions edge) => edge.TestMode ? "test" : "production";
    static string? Embedded(EdgeOptions edge) => edge.TestMode ? edge.MqttTestPasswordDpapi : edge.MqttProductionPasswordDpapi;
    static byte[] Entropy(EdgeOptions edge) => Encoding.UTF8.GetBytes("HF811 MQTT configuration " + EnvironmentFor(edge));

    public static bool HasConfigurationPassword(EdgeOptions edge, string? dir = null) =>
        Embedded(edge) is { } stored ? stored.Length != 0 : HasPasswordForEnvironment(EnvironmentFor(edge), dir);

    public static string ReadConfigurationPassword(EdgeOptions edge, string? dir = null)
    {
        var stored = Embedded(edge);
        if (stored is null) return ReadForEnvironment(EnvironmentFor(edge), dir);
        if (stored.Length == 0) return "";
        byte[] raw = ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy(edge), DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(raw); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    public static void SetConfigurationPassword(EdgeOptions edge, string? password, bool clear = false)
    {
        if (password is null && !clear) return;
        string stored = "";
        if (password is not null)
        {
            byte[] raw = Encoding.UTF8.GetBytes(password);
            try { stored = Convert.ToBase64String(ProtectedData.Protect(raw, Entropy(edge), DataProtectionScope.CurrentUser)); }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
        if (edge.TestMode) edge.MqttTestPasswordDpapi = stored;
        else edge.MqttProductionPasswordDpapi = stored;
    }

    public static void ClearForEnvironment(string environment, string? dir = null)
    {
        string scoped = EnvFileName(environment, dir);
        if (File.Exists(scoped)) File.Delete(scoped);
    }

    public static void Save(string value) => SaveToPath(LegacyFileName(), value);
    public static string Read() => File.Exists(LegacyFileName()) ? ReadFromPath(LegacyFileName()) : "";
    public static void Clear()
    {
        if (File.Exists(LegacyFileName())) File.Delete(LegacyFileName());
        ClearForEnvironment("test");
        ClearForEnvironment("production");
    }

    static void SaveToPath(string fileName, string value)
    {
        byte[] raw = Encoding.UTF8.GetBytes(value);
        string tmp = fileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fileName)!);
            File.WriteAllBytes(tmp, ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser));
            File.Move(tmp, fileName, true);
        }
        finally { CryptographicOperations.ZeroMemory(raw); if (File.Exists(tmp)) File.Delete(tmp); }
    }

    static string ReadFromPath(string fileName)
    {
        var raw = ProtectedData.Unprotect(File.ReadAllBytes(fileName), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(raw); } finally { CryptographicOperations.ZeroMemory(raw); }
    }
}
public static partial class MqttTransport
{
    static string Root(Settings cfg) => cfg.Edge.IsManaged ? ManagedProtocol.Root(cfg, ManagedIdentity.LoadOrCreate()) : $"{cfg.Edge.MqttPrefix}/{(cfg.Edge.TestMode ? "test" : "production")}/{cfg.CollectorId}";
    static MqttClientOptions Options(Settings cfg, bool probe = false)
    {
        var e = cfg.Edge;
        var b = new MqttClientOptionsBuilder().WithTcpServer(e.MqttHost,e.MqttPort)
            .WithClientId((e.IsManaged ? ManagedIdentity.LoadOrCreate() : cfg.CollectorId) + (e.TestMode ? "-test" : "-prod") + (probe ? "-probe-" + Guid.NewGuid().ToString("N")[..8] : ""))
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30)).WithCleanSession();
        if (e.MqttTls)
        {
            b.WithTlsOptions(t =>
            {
                t.UseTls();
                t.WithSslProtocols(SslProtocols.Tls12 | SslProtocols.Tls13);
                if (!string.IsNullOrWhiteSpace(e.MqttCaFile) || !string.IsNullOrWhiteSpace(e.MqttTrustedRootSha256))
                {
                    t.WithCertificateValidationHandler(ctx =>
                        TlsTrustValidator.ValidateServerCertificate(ctx.Certificate, ctx.Chain, ctx.SslPolicyErrors, e.MqttCaFile, e.MqttTrustedRootSha256));
                }
            });
        }
        if (!string.IsNullOrEmpty(e.MqttUsername)) b.WithCredentials(e.MqttUsername, MqttSecrets.ReadConfigurationPassword(e));
        if (!probe) b.WithWillTopic(Root(cfg)+"/status").WithWillPayload("offline")
            .WithWillRetain(true).WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce);
        return b.Build();
    }
    static async Task PublishAsync(IMqttClient client, string topic, string payload, bool retain, CancellationToken token)
    {
        var msg = new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(payload)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).WithRetainFlag(retain).Build();
        var result = await client.PublishAsync(msg, token);
        if ((int)result.ReasonCode >= 128) throw new IOException($"MQTT publish rejected: {result.ReasonCode}");
    }
    public static async Task ProbeAsync(Settings cfg, CancellationToken token)
    {
        using var client = new MqttFactory().CreateMqttClient();
        var result = await client.ConnectAsync(Options(cfg, true), token);
        if ((int)result.ResultCode != 0) throw new IOException($"MQTT connect rejected: {result.ResultCode}");
        await client.DisconnectAsync(new MqttClientDisconnectOptions(), token);
    }
    public static async Task RunAsync(Settings cfg, ScanStore store, CancellationToken token)
    {
        if (!cfg.Edge.MqttEnabled) { await Task.Delay(Timeout.Infinite, token); return; }
        if (cfg.Edge.IsManaged) { await RunManagedAsync(cfg, store, token); return; }
        string root = Root(cfg);
        int failures = 0;
        while (!token.IsCancellationRequested)
        {
            using var client = new MqttFactory().CreateMqttClient();
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    var result = await client.ConnectAsync(Options(cfg), timeout.Token);
                    if ((int)result.ResultCode != 0) throw new IOException($"MQTT connect rejected: {result.ResultCode}");
                    await PublishAsync(client, root+"/status", "online", true, timeout.Token);

                }
                // Inventory is additive. A rejected inventory topic must not block existing scan delivery.
                try
                {
                    using var inventoryTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    inventoryTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                    // Inventory is configuration metadata, not evidence that a physical scanner is connected.
                    var devices = new List<object>();
                    if (cfg.ScannerProfiles.Count > 0)
                        foreach (var p in cfg.ScannerProfiles)
                            devices.Add(new { device_id=p.DeviceId.Trim(), role=p.Role, kind=p.Transport });
                    else if (cfg.Edge.PrimaryTcpEnabled)
                        devices.Add(new { device_id=cfg.DeviceId, role=cfg.Edge.PrimaryRole, kind="tcp-"+cfg.Mode });
                    foreach (var d in cfg.Edge.Devices)
                        devices.Add(new { device_id=d.DeviceId, role=d.Role, kind=d.Kind });
                    var inventory = JsonSerializer.Serialize(new { schema_version=1, collector_id=cfg.CollectorId,
                        environment=cfg.Edge.TestMode ? "test" : "production",
                        agent_version=typeof(MqttTransport).Assembly.GetName().Version?.ToString() ?? "unknown", devices });
                    await PublishAsync(client, root+"/inventory", inventory, true, inventoryTimeout.Token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    AppLog.WriteLine($"[MQTT] Inventory unavailable: {ex.GetType().Name}");
                }
                AppLog.WriteLine($"[MQTT] Connected ({(cfg.Edge.TestMode ? "TEST" : "PRODUCTION")})");
                DateTimeOffset nextHeartbeat = DateTimeOffset.MinValue;
                while (!token.IsCancellationRequested && client.IsConnected)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    if (DateTimeOffset.UtcNow >= nextHeartbeat)
                    {
                        await PublishAsync(client, root+"/heartbeat", DateTimeOffset.UtcNow.ToString("O"), false, timeout.Token);
                        nextHeartbeat = DateTimeOffset.UtcNow.AddSeconds(30);
                    }
                    foreach (var e in store.PendingMqttBatch(25))
                    {
                        string payload = JsonSerializer.Serialize(new { schema_version=1, collector_id=cfg.CollectorId,
                            environment=cfg.Edge.TestMode ? "test" : "production", device_role=cfg.ScannerProfiles.FirstOrDefault(p=>p.DeviceId.Trim()==e.DeviceId)?.Role ?? cfg.Edge.RoleOf(e.DeviceId,cfg.DeviceId), scan=e });
                        await PublishAsync(client, root+"/scan", payload, false, timeout.Token);
                        store.MarkMqttDelivered(e.EventId); // Broker PUBACK only; not MES confirmation.
                    }
                    failures = 0;
                    await Task.Delay(250, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { failures = Math.Min(6, failures+1); AppLog.WriteLine($"[MQTT] Retry: {ex.GetType().Name}"); }
            finally
            {
                if (client.IsConnected)
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await PublishAsync(client, root+"/status", "offline", true, timeout.Token);
                        await client.DisconnectAsync(new MqttClientDisconnectOptions(), timeout.Token);
                    }
                    catch { /* Broker LWT handles unexpected disconnection. */ }
                }
            }
            if (!token.IsCancellationRequested) await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 1 << failures)), token);
        }
    }
}
