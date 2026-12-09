using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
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
    /// <summary>Validate the root chosen by the operator against a SHA-256 from a trusted channel.</summary>
    public static string CheckApprovedRoot(string path, string fingerprint)
    {
        string expected = fingerprint.Replace(":", "").Trim().ToUpperInvariant();
        if (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit))
            throw new ArgumentException("請輸入由 IT 可信管道取得的完整 SHA-256 根憑證指紋。");

        var roots = new X509Certificate2Collection();
        try
        {
            roots.ImportFromPemFile(path);
            if (roots.Count != 1 || !IsTrustedRoot(roots[0]) ||
                !string.Equals(expected, roots[0].GetCertHashString(HashAlgorithmName.SHA256), StringComparison.Ordinal))
                throw new InvalidDataException("根憑證檔必須只含一張有效根憑證，並符合已核准的 SHA-256 指紋。");
            return expected;
        }
        finally
        {
            foreach (var root in roots) root.Dispose();
        }
    }

    static bool IsTrustedRoot(X509Certificate2 root) =>
        root.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority) &&
        root.SubjectName.RawData.AsSpan().SequenceEqual(root.IssuerName.RawData) &&
        DateTime.UtcNow >= root.NotBefore.ToUniversalTime() && DateTime.UtcNow <= root.NotAfter.ToUniversalTime();

    public static bool ValidateServerCertificate(
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors,
        string? customCaFile,
        string? approvedRootSha256 = null)
    {
        if (certificate is null) return false;
        // Hostname / IP SAN mismatch MUST NEVER be ignored.
        if (sslPolicyErrors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)) return false;
        if (sslPolicyErrors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable)) return false;

        if (string.IsNullOrWhiteSpace(customCaFile))
        {
            return string.IsNullOrWhiteSpace(approvedRootSha256) && sslPolicyErrors == SslPolicyErrors.None;
        }
        if (!File.Exists(customCaFile)) return false;

        using var serverCert = new X509Certificate2(certificate);
        var roots = new X509Certificate2Collection();
        try
        {
            roots.ImportFromPemFile(customCaFile);
            if (roots.Count == 0 || roots.Cast<X509Certificate2>().Any(root => !IsTrustedRoot(root)))
                return false;
            if (!string.IsNullOrWhiteSpace(approvedRootSha256) &&
                (roots.Count != 1 || !string.Equals(approvedRootSha256, roots[0].GetCertHashString(HashAlgorithmName.SHA256), StringComparison.Ordinal)))
                return false;

            using var customChain = new X509Chain();
            customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            customChain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return false;
        }
        finally
        {
            foreach (var root in roots) root.Dispose();
        }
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

    public static HttpClient CreateHttpClient(string? customCaFile = null, string? approvedRootSha256 = null)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        };
        if (!string.IsNullOrWhiteSpace(customCaFile) || !string.IsNullOrWhiteSpace(approvedRootSha256))
        {
            handler.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
                TlsTrustValidator.ValidateServerCertificate(cert, chain, errors, customCaFile, approvedRootSha256);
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
        CancellationToken token = default,
        string? approvedRootSha256 = null)
    {
        string cleanCode = (enrollmentCode ?? "").Trim();
        if (cleanCode.Length < 12)
            throw new ArgumentException("請輸入有效的 SODA Enrollment Code");
        if (!ManagedProtocol.ValidId(collectorId?.Trim()))
            throw new ArgumentException("Collector ID 格式無效（僅允許英數、.、_、-）");

        Uri endpoint = BuildEnrollEndpoint(sodaServerUrl);
        string installationId = installationIdOverride ?? ManagedIdentity.LoadOrCreate();
        string agentVersion = typeof(SodaEnrollmentClient).Assembly.GetName().Version?.ToString() ?? "2.3.1";

        var payload = JsonSerializer.Serialize(new
        {
            enrollment_code = cleanCode,
            installation_id = installationId,
            collector_id = collectorId!.Trim(),
            agent_version = agentVersion,
        });

        using HttpClient? ownedClient = httpClientOverride is null ? CreateHttpClient(customCaFile, approvedRootSha256) : null;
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
    /// Builds an EdgeOptions snapshot containing only a Windows DPAPI-encrypted password.
    /// Does NOT touch existing SQLite outbox or installation-id.txt.
    /// </summary>
    public static EdgeOptions ApplyEnrollment(
        EdgeOptions? existing,
        string sodaServerUrl,
        SodaEnrollmentResult enrolled)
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

        MqttSecrets.SetConfigurationPassword(updated, enrolled.MqttPassword);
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
