using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HF811Collector;

/// <summary>
/// Application-scoped X.509 certificate validator.
/// Preserves strict Hostname / IP SAN verification (RemoteCertificateNameMismatch ALWAYS fails),
/// certificate expiry checks, and TLS 1.2+ enforcement while allowing an IT-approved custom CA PEM file.
/// </summary>
public static class TlsTrustValidator
{
    public static bool ValidateServerCertificate(
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors,
        string? customCaFile)
    {
        if (certificate is null) return false;
        // Hostname / IP SAN mismatch MUST NEVER be ignored.
        if (sslPolicyErrors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)) return false;
        if (sslPolicyErrors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable)) return false;

        if (string.IsNullOrWhiteSpace(customCaFile))
        {
            return sslPolicyErrors == SslPolicyErrors.None;
        }
        if (!File.Exists(customCaFile)) return false;

        using var serverCert = new X509Certificate2(certificate);
        var roots = new X509Certificate2Collection();
        roots.ImportFromPemFile(customCaFile);
        if (roots.Count == 0) return false;

        using var customChain = new X509Chain();
        customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        customChain.ChainPolicy.CustomTrustStore.AddRange(roots);
        if (chain is not null)
        {
            foreach (var elem in chain.ChainElements)
            {
                if (!string.Equals(elem.Certificate.Thumbprint, serverCert.Thumbprint, StringComparison.OrdinalIgnoreCase))
                    customChain.ChainPolicy.ExtraStore.Add(elem.Certificate);
            }
        }
        return customChain.Build(serverCert);
    }

    public static string ClassifySslFailure(X509Certificate? cert, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
            return "Hostname / IP SAN 不符合（請核對 Broker 憑證 SAN 與連線位址）";
        if (cert is not null)
        {
            using var x2 = new X509Certificate2(cert);
            var now = DateTime.UtcNow;
            if (now > x2.NotAfter.ToUniversalTime() || now < x2.NotBefore.ToUniversalTime())
                return $"TLS 憑證過期或尚未生效（效期至 {x2.NotAfter.ToLocalTime():yyyy-MM-dd HH:mm}）";
        }
        if (chain is not null)
        {
            foreach (var st in chain.ChainStatus)
            {
                if (st.Status == X509ChainStatusFlags.NotTimeValid)
                    return "TLS 憑證鏈已過期";
                if (st.Status is X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.PartialChain)
                    return "CA 不受信任（請匯入 IT 核准的 Factory Root CA 或指定本機 CA 檔）";
            }
        }
        return $"TLS 驗證失敗（{errors}）";
    }
}

public sealed class SodaEnrollmentResult
{
    [JsonPropertyName("installation_pk")] public int InstallationPk { get; set; }
    [JsonPropertyName("installation_id")] public string InstallationId { get; set; } = "";
    [JsonPropertyName("environment")] public string Environment { get; set; } = "test";
    [JsonPropertyName("mqtt_host")] public string MqttHost { get; set; } = "";
    [JsonPropertyName("mqtt_port")] public int MqttPort { get; set; } = 8883;
    [JsonPropertyName("mqtt_tls")] public bool MqttTls { get; set; } = true;
    [JsonPropertyName("mqtt_username")] public string MqttUsername { get; set; } = "";
    [JsonPropertyName("mqtt_password")] public string MqttPassword { get; set; } = "";
    [JsonPropertyName("topic_prefix")] public string TopicPrefix { get; set; } = "factory/collector";
    [JsonPropertyName("topic_root")] public string TopicRoot { get; set; } = "";
    [JsonPropertyName("credential_version")] public int CredentialVersion { get; set; } = 1;
    [JsonPropertyName("policy_version")] public string PolicyVersion { get; set; } = "";
    [JsonPropertyName("ca_sha256_fingerprint")] public string? CaSha256Fingerprint { get; set; }
    [JsonPropertyName("network_policy_summary")] public string? NetworkPolicySummary { get; set; }
}

/// <summary>
/// Zero-touch SODA Enrollment client (Data Collector 2.3.0 / SODA-EDGE-002).
/// Sends immutable Installation UUID + one-time Enrollment Code over verified HTTPS,
/// stores returned MQTT password strictly in environment-isolated Windows DPAPI,
/// and NEVER writes plaintext password to config.json or clears existing SQLite outbox.
/// </summary>
public static class SodaEnrollmentClient
{
    public static Uri BuildEnrollEndpoint(string sodaServerUrl)
    {
        if (string.IsNullOrWhiteSpace(sodaServerUrl))
            throw new ArgumentException("請輸入 SODA Server URL");
        if (!Uri.TryCreate(sodaServerUrl.Trim().TrimEnd('/'), UriKind.Absolute, out var uri))
            throw new ArgumentException("SODA Server URL 格式無效");
        bool isLoopback = EdgeOptions.IsLoopback(uri.Host);
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            (uri.Scheme != "https" && !(uri.Scheme == "http" && isLoopback)))
            throw new ArgumentException("SODA 設備註冊必須使用受信任的 HTTPS 連線（僅本機 loopback 測試允許 HTTP）");

        string path = uri.AbsolutePath.TrimEnd('/');
        string full = path.EndsWith("/api", StringComparison.OrdinalIgnoreCase)
            ? $"{uri.GetLeftPart(UriPartial.Authority)}{path}/edge/enroll"
            : $"{uri.GetLeftPart(UriPartial.Authority)}{path}/api/edge/enroll";
        return new Uri(full);
    }

    public static HttpClient CreateHttpClient(string? customCaFile = null)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        };
        if (!string.IsNullOrWhiteSpace(customCaFile))
        {
            handler.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
                TlsTrustValidator.ValidateServerCertificate(cert, chain, errors, customCaFile);
        }
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
    }

    public static async Task<SodaEnrollmentResult> EnrollAsync(
        string sodaServerUrl,
        string enrollmentCode,
        string collectorId,
        string? installationIdOverride = null,
        string? customCaFile = null,
        HttpClient? httpClientOverride = null,
        CancellationToken token = default)
    {
        string cleanCode = (enrollmentCode ?? "").Trim();
        if (cleanCode.Length < 12)
            throw new ArgumentException("請輸入有效的 SODA Enrollment Code");
        if (!ManagedProtocol.ValidId(collectorId?.Trim()))
            throw new ArgumentException("Collector ID 格式無效（僅允許英數、.、_、-）");

        Uri endpoint = BuildEnrollEndpoint(sodaServerUrl);
        string installationId = installationIdOverride ?? ManagedIdentity.LoadOrCreate();
        string agentVersion = typeof(SodaEnrollmentClient).Assembly.GetName().Version?.ToString() ?? "2.3.0";

        var payload = JsonSerializer.Serialize(new
        {
            enrollment_code = cleanCode,
            installation_id = installationId,
            collector_id = collectorId!.Trim(),
            agent_version = agentVersion,
        });

        using HttpClient? ownedClient = httpClientOverride is null ? CreateHttpClient(customCaFile) : null;
        HttpClient client = httpClientOverride ?? ownedClient!;

        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(endpoint, content, token);
        string body = await response.Content.ReadAsStringAsync(token);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"SODA 設備註冊遭拒 (HTTP {(int)response.StatusCode})；請確認註冊碼及伺服器設定。");
        }

        var result = JsonSerializer.Deserialize<SodaEnrollmentResult>(body)
            ?? throw new InvalidDataException("SODA 註冊回應格式無效");

        if (string.IsNullOrWhiteSpace(result.MqttHost) ||
            string.IsNullOrWhiteSpace(result.MqttUsername) ||
            string.IsNullOrWhiteSpace(result.MqttPassword))
        {
            throw new InvalidDataException("SODA 註冊回應缺少必要 MQTT 連線設定");
        }
        if (!string.Equals(result.InstallationId, installationId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("SODA 回傳的 Installation UUID 與本機身分不符");
        }
        ValidateProfile(result, installationId);
        return result;
    }

    public static void ValidateProfile(SodaEnrollmentResult result, string expectedId)
    {
        if (!Guid.TryParseExact(expectedId, "D", out var id) || id == Guid.Empty ||
            result.InstallationId != id.ToString("D") || result.Environment is not ("test" or "production") ||
            !result.MqttTls || result.MqttPort is < 1 or > 65535 || string.IsNullOrWhiteSpace(result.MqttHost) ||
            Uri.CheckHostName(result.MqttHost) == UriHostNameType.Unknown || result.TopicPrefix != "factory/collector" ||
            result.TopicRoot != $"factory/collector/v3/{result.Environment}/{id:D}" || result.CredentialVersion < 1 ||
            string.IsNullOrWhiteSpace(result.MqttPassword))
            throw new InvalidDataException("SODA 回傳不符合安全的 MQTT v3 設備設定");
        string username = $"edge-{(result.Environment == "test" ? "test" : "prod")}-{id:D}" +
            (result.CredentialVersion == 1 ? "" : $"-v{result.CredentialVersion}");
        if (result.MqttUsername != username) throw new InvalidDataException("SODA MQTT 帳號與設備身分不符");
    }

    /// <summary>
    /// Applies enrollment result into EdgeOptions and saves password strictly into environment-isolated DPAPI.
    /// Does NOT touch existing SQLite outbox or installation-id.txt.
    /// </summary>
    public static EdgeOptions ApplyEnrollment(
        EdgeOptions? existing,
        string sodaServerUrl,
        SodaEnrollmentResult enrolled,
        string? secretBaseDir = null, bool persistSecret = true)
    {
        var updated = existing is null
            ? new EdgeOptions()
            : JsonSerializer.Deserialize<EdgeOptions>(JsonSerializer.Serialize(existing))!;

        ValidateProfile(enrolled, enrolled.InstallationId);
        bool isTest = enrolled.Environment == "test";
        updated.TestMode = isTest;
        updated.MqttEnabled = true;
        updated.ManagedMqtt = true;
        updated.MqttHost = enrolled.MqttHost.Trim();
        updated.MqttPort = enrolled.MqttPort;
        updated.MqttTls = enrolled.MqttTls;
        updated.MqttUsername = enrolled.MqttUsername.Trim();
        updated.MqttPrefix = string.IsNullOrWhiteSpace(enrolled.TopicPrefix) ? "factory/collector" : enrolled.TopicPrefix.Trim();
        updated.SodaServerUrl = sodaServerUrl.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(enrolled.CaSha256Fingerprint))
            updated.MqttCaSha256Fingerprint = enrolled.CaSha256Fingerprint.Trim();

        // Save password ONLY into Windows DPAPI scoped by environment (never config.json).
        if (persistSecret) MqttSecrets.SaveForEnvironment(isTest ? "test" : "production", enrolled.MqttPassword, secretBaseDir);
        return updated;
    }

    static string ExtractErrorDetail(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                return detail.GetString() ?? body;
        }
        catch { }
        return string.IsNullOrWhiteSpace(body) ? "請確認 Enrollment Code 尚未過期或已使用" : body[..Math.Min(body.Length, 180)];
    }
}
