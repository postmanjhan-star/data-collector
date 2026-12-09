using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace HF811Collector;

/// <summary>
/// Self-tests for Data Collector 2.3.0 Enrollment, DPAPI environment isolation, and custom CA TLS validation.
/// </summary>
public static class SodaEnrollmentSelfTest
{
    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("SODA ENROLLMENT SELFTEST FAILED: " + message);
    }

    public static void Run()
    {
        TestEnvironmentIsolatedDpapiSecrets();
        TestEnrollmentClientPreservesIdentityAndOutbox().GetAwaiter().GetResult();
        TestCustomCaTlsValidation();
        Console.WriteLine("SODA ENROLLMENT SELFTEST PASS: env-isolated DPAPI, enrollment client, outbox preservation, custom CA TLS");
    }

    static void TestEnvironmentIsolatedDpapiSecrets()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dc-dpapi-iso-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "mqtt-password.dpapi"), new byte[] { 1, 2, 3 });
            Require(!MqttSecrets.HasPasswordForEnvironment("test", dir) && !MqttSecrets.HasPasswordForEnvironment("production", dir), "Legacy credential must not cross environments");
            Require(MqttSecrets.ReadForEnvironment("test", dir) == "" && MqttSecrets.ReadForEnvironment("production", dir) == "", "Legacy fallback forbidden");
            MqttSecrets.SaveForEnvironment("test", "test-secret-123456", dir);
            MqttSecrets.SaveForEnvironment("production", "prod-secret-987654", dir);

            Require(MqttSecrets.ReadForEnvironment("test", dir) == "test-secret-123456", "Test DPAPI secret mismatch");
            Require(MqttSecrets.ReadForEnvironment("production", dir) == "prod-secret-987654", "Prod DPAPI secret mismatch");

            Require(!MqttSecrets.CommitForEnvironment("test", "new-secret", false, () => false, dir), "Failed config save must not commit");
            Require(MqttSecrets.ReadForEnvironment("test", dir) == "test-secret-123456", "Old secret must be restored after failed config save");
            Require(MqttSecrets.ReadForEnvironment("production", dir) == "prod-secret-987654", "Other environment unchanged");
            // Clearing test secret must NOT affect production secret!
            MqttSecrets.ClearForEnvironment("test", dir);
            Require(MqttSecrets.ReadForEnvironment("test", dir) == "", "Test secret was not cleared");
            Require(MqttSecrets.ReadForEnvironment("production", dir) == "prod-secret-987654", "Production secret affected by test clear");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    static async Task TestEnrollmentClientPreservesIdentityAndOutbox()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dc-enroll-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string id = ManagedIdentity.LoadOrCreate(dir);
            string legacyDb = Path.Combine(dir, "scans.sqlite3");
            string managedTestDb = EdgeRuntime.DatabaseFor(legacyDb, true, true);
            using (var store = new ScanStore(managedTestDb, 0, "NOREAD"))
            {
                store.Save("PENDING-BEFORE-ENROLL"u8.ToArray(), "TOP", "test");
            }

            // Mock HTTP handler for /api/edge/enroll
            var handler = new StubEnrollHandler(id);
            using var http = new HttpClient(handler);

            // Non-HTTPS non-loopback URL must be rejected
            bool rejectedHttp = false;
            try { SodaEnrollmentClient.BuildEnrollEndpoint("http://192.168.16.16"); }
            catch (ArgumentException) { rejectedHttp = true; }
            Require(rejectedHttp, "Non-loopback HTTP enrollment URL must be rejected");

            // Valid enrollment succeeds
            var enrolled = await SodaEnrollmentClient.EnrollAsync(
                "https://192.168.16.16",
                "SODA-ENR-valid-test-token-12345",
                "SMT-LINE01-PC01",
                installationIdOverride: id,
                httpClientOverride: http);

            enrolled.MqttTls = false;
            bool rejectedTls = false;
            try { SodaEnrollmentClient.ValidateProfile(enrolled, id); } catch (InvalidDataException) { rejectedTls = true; }
            Require(rejectedTls, "Enrollment must reject plaintext MQTT");
            enrolled.MqttTls = true;
            enrolled.Environment = "invalid";
            bool rejectedEnv = false;
            try { SodaEnrollmentClient.ValidateProfile(enrolled, id); } catch (InvalidDataException) { rejectedEnv = true; }
            Require(rejectedEnv, "Enrollment must reject unknown environment");
            enrolled.Environment = "test";
            var edge = SodaEnrollmentClient.ApplyEnrollment(new EdgeOptions(), "https://192.168.16.16", enrolled, dir);
            Require(edge.IsManaged && edge.TestMode && edge.MqttHost == "192.168.16.21" && edge.MqttPort == 8883, "Applied EdgeOptions mismatch");
            Require(MqttSecrets.ReadForEnvironment("test", dir) == enrolled.MqttPassword, "Enrolled password not stored in test DPAPI");

            // Serialized config JSON must NEVER contain the password
            string configJson = JsonSerializer.Serialize(edge);
            Require(!configJson.Contains(enrolled.MqttPassword, StringComparison.Ordinal), "Password leaked into config JSON!");

            // Existing pending scan in SQLite outbox MUST be preserved untouched!
            using (var store = new ScanStore(managedTestDb, 0, "NOREAD"))
            {
                Require(store.PendingMqttBatch(10).Count == 1, "Enrollment must NOT clear existing pending SQLite outbox!");
            }

            // Expired / rejected code raises InvalidOperationException
            bool rejectedCode = false;
            try
            {
                await SodaEnrollmentClient.EnrollAsync(
                    "https://192.168.16.16",
                    "SODA-ENR-expired-token-00000",
                    "SMT-LINE01-PC01",
                    installationIdOverride: id,
                    httpClientOverride: http);
            }
            catch (InvalidOperationException) { rejectedCode = true; }
            Require(rejectedCode, "Expired enrollment code must be rejected");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    static void TestCustomCaTlsValidation()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dc-tls-ca-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var rootReq = new CertificateRequest("CN=Test Factory Root CA", rootKey, HashAlgorithmName.SHA256);
            rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 1, true));
            rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            using var rootCert = rootReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

            using var otherRootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var otherReq = new CertificateRequest("CN=Rogue CA", otherRootKey, HashAlgorithmName.SHA256);
            otherReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 1, true));
            using var otherRoot = otherReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

            using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var leafReq = new CertificateRequest("CN=192.168.16.21", leafKey, HashAlgorithmName.SHA256);
            var san = new SubjectAlternativeNameBuilder();
            san.AddIpAddress(IPAddress.Parse("192.168.16.21"));
            leafReq.CertificateExtensions.Add(san.Build());
            using var leafCert = leafReq.Create(rootCert, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(5), new byte[] { 1, 2, 3, 4 });

            string caPath = Path.Combine(dir, "root.pem");
            File.WriteAllText(caPath, rootCert.ExportCertificatePem());
            string rogueCaPath = Path.Combine(dir, "rogue.pem");
            File.WriteAllText(rogueCaPath, otherRoot.ExportCertificatePem());

            // Valid chain + trusted custom CA passes
            Require(TlsTrustValidator.ValidateServerCertificate(leafCert, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors, caPath),
                "Valid leaf signed by custom CA must pass");

            // Hostname / IP SAN mismatch MUST fail even with trusted CA
            Require(!TlsTrustValidator.ValidateServerCertificate(leafCert, null, System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch, caPath),
                "Hostname / IP SAN mismatch must ALWAYS fail");

            // Untrusted CA MUST fail
            Require(!TlsTrustValidator.ValidateServerCertificate(leafCert, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors, rogueCaPath),
                "Leaf signed by untrusted CA must fail");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    sealed class StubEnrollHandler : HttpMessageHandler
    {
        readonly string _expectedId;
        public StubEnrollHandler(string expectedId) => _expectedId = expectedId;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(body);
            string code = doc.RootElement.GetProperty("enrollment_code").GetString() ?? "";
            if (code != "SODA-ENR-valid-test-token-12345")
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"detail":"Enrollment code has expired"}""", Encoding.UTF8, "application/json")
                };
            }
            string resp = JsonSerializer.Serialize(new
            {
                installation_pk = 10,
                installation_id = _expectedId,
                environment = "test",
                mqtt_host = "192.168.16.21",
                mqtt_port = 8883,
                mqtt_tls = true,
                mqtt_username = $"edge-test-{_expectedId}",
                mqtt_password = "CSPRNG-generated-secret-password-256bit",
                topic_prefix = "factory/collector",
                topic_root = $"factory/collector/v3/test/{_expectedId}",
                credential_version = 1,
                policy_version = "v3.1",
                ca_sha256_fingerprint = "62:31:3F:97:AA",
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(resp, Encoding.UTF8, "application/json")
            };
        }
    }
}
