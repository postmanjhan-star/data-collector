using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace HF811Collector;

public sealed record DiagnosticCheckItem(string Stage, string Status, string Detail);

/// <summary>
/// Step-by-step connection diagnostic wizard (SODA-EDGE-002 Section 11 & 13).
/// Explicitly distinguishes TCP/Firewall, TLS expiry/CA/SAN, MQTT Auth, Topic ACL,
/// Inventory/Heartbeat readiness, and SODA Application ACK.
/// </summary>
public static class SodaDiagnostics
{
    public static async Task<List<DiagnosticCheckItem>> RunAsync(Settings cfg, CancellationToken token)
    {
        var results = new List<DiagnosticCheckItem>();
        var edge = cfg.Edge;
        string env = edge.TestMode ? "test" : "production";
        string installationId = ManagedIdentity.LoadOrCreate();

        // 1. SODA HTTPS API check (if configured)
        if (!string.IsNullOrWhiteSpace(edge.SodaServerUrl))
        {
            try
            {
                string baseUrl = edge.SodaServerUrl.Trim().TrimEnd('/');
                string healthUrl = baseUrl.EndsWith("/api", StringComparison.OrdinalIgnoreCase)
                    ? $"{baseUrl}/health"
                    : $"{baseUrl}/api/health";
                using var http = SodaEnrollmentClient.CreateHttpClient(edge.MqttCaFile);
                using var resp = await http.GetAsync(healthUrl, token);
                results.Add(new DiagnosticCheckItem(
                    "SODA HTTPS API",
                    resp.IsSuccessStatusCode ? "PASS" : "WARN",
                    resp.IsSuccessStatusCode ? $"連線成功 (HTTP {(int)resp.StatusCode})" : $"HTTP {(int)resp.StatusCode}"));
            }
            catch (Exception ex)
            {
                results.Add(new DiagnosticCheckItem("SODA HTTPS API", "FAIL", $"無法連線：{ex.GetType().Name} · {ex.Message}"));
            }
        }
        else
        {
            results.Add(new DiagnosticCheckItem("SODA HTTPS API", "INFO", "未設定 SODA Server URL（手動 MQTT 模式可略過）"));
        }

        if (string.IsNullOrWhiteSpace(edge.MqttHost))
        {
            results.Add(new DiagnosticCheckItem("TCP Broker Connectivity", "FAIL", "尚未設定 MQTT Broker Host"));
            return results;
        }

        // 2. TCP Broker Connectivity (distinguishes Firewall Denied / Timeout vs Connection Refused)
        using var tcp = new TcpClient();
        try
        {
            using var tcpCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            tcpCts.CancelAfter(TimeSpan.FromSeconds(5));
            await tcp.ConnectAsync(edge.MqttHost, edge.MqttPort, tcpCts.Token);
            results.Add(new DiagnosticCheckItem("TCP Broker Connectivity", "PASS", $"已連通 {edge.MqttHost}:{edge.MqttPort}"));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            results.Add(new DiagnosticCheckItem("TCP Broker Connectivity", "FAIL", $"Firewall Denied 或連線逾時（{edge.MqttHost}:{edge.MqttPort} 無回應，請確認 FACTORY_MQTTS 白名單）"));
            return results;
        }
        catch (SocketException ex)
        {
            results.Add(new DiagnosticCheckItem("TCP Broker Connectivity", "FAIL", $"TCP 無法連線（{ex.SocketErrorCode}）：{ex.Message}"));
            return results;
        }

        // 3. TLS Certificate Verification (distinguishes Expired vs Untrusted CA vs Hostname/IP SAN mismatch)
        if (edge.MqttTls)
        {
            string? tlsReason = null;
            using var ssl = new SslStream(
                tcp.GetStream(),
                leaveInnerStreamOpen: false,
                (sender, cert, chain, errors) =>
                {
                    bool ok = TlsTrustValidator.ValidateServerCertificate(cert, chain, errors, edge.MqttCaFile);
                    if (!ok) tlsReason = TlsTrustValidator.ClassifySslFailure(cert, chain, errors);
                    return ok;
                });
            try
            {
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = edge.MqttHost,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, token);
                results.Add(new DiagnosticCheckItem("TLS Certificate Verification", "PASS", $"TLS 驗證通過（{ssl.SslProtocol} · SAN={edge.MqttHost}）"));
            }
            catch (Exception ex)
            {
                results.Add(new DiagnosticCheckItem("TLS Certificate Verification", "FAIL", tlsReason ?? $"TLS 交握失敗：{ex.Message}"));
                return results;
            }
        }
        else
        {
            results.Add(new DiagnosticCheckItem("TLS Certificate Verification", "WARN", "未啟用 TLS（正式環境與 SODA v3 禁止明文連線）"));
        }

        // 4 & 5. MQTT Authentication + Topic ACL Subscribe Verification
        if (!MqttSecrets.HasPasswordForEnvironment(env))
        {
            results.Add(new DiagnosticCheckItem("MQTT Authentication", "FAIL", $"尚未儲存 {env} 環境的 DPAPI MQTT 密碼"));
            return results;
        }

        using var mqtt = new MqttFactory().CreateMqttClient();
        try
        {
            string root = ManagedProtocol.Root(cfg, installationId);
            var optBuilder = new MqttClientOptionsBuilder()
                .WithTcpServer(edge.MqttHost, edge.MqttPort)
                .WithClientId(edge.MqttUsername + "-diag-" + Guid.NewGuid().ToString("N")[..6])
                .WithCredentials(edge.MqttUsername, MqttSecrets.ReadForEnvironment(env))
                .WithKeepAlivePeriod(TimeSpan.FromSeconds(20))
                .WithCleanSession();
            if (edge.MqttTls)
            {
                optBuilder.WithTlsOptions(t =>
                {
                    t.UseTls();
                    t.WithSslProtocols(SslProtocols.Tls12 | SslProtocols.Tls13);
                    if (!string.IsNullOrWhiteSpace(edge.MqttCaFile))
                    {
                        t.WithCertificateValidationHandler(ctx =>
                            TlsTrustValidator.ValidateServerCertificate(ctx.Certificate, ctx.Chain, ctx.SslPolicyErrors, edge.MqttCaFile));
                    }
                });
            }

            using var connCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            connCts.CancelAfter(TimeSpan.FromSeconds(8));
            var connRes = await mqtt.ConnectAsync(optBuilder.Build(), connCts.Token);
            if (connRes.ResultCode is MqttClientConnectResultCode.BadUserNameOrPassword or MqttClientConnectResultCode.NotAuthorized)
            {
                results.Add(new DiagnosticCheckItem("MQTT Authentication", "FAIL", $"MQTT 帳密錯誤或帳號已被撤銷（{connRes.ResultCode}）"));
                return results;
            }
            if ((int)connRes.ResultCode != 0)
            {
                results.Add(new DiagnosticCheckItem("MQTT Authentication", "FAIL", $"Broker 拒絕連線（{connRes.ResultCode}）"));
                return results;
            }
            results.Add(new DiagnosticCheckItem("MQTT Authentication", "PASS", $"帳號 {edge.MqttUsername} 認證成功"));

            // Step 5: Verify ACK subscription ACL
            var subRes = await mqtt.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                .WithTopicFilter(f => f.WithTopic(root + "/ack").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                .Build(), connCts.Token);
            bool ackAllowed = subRes.Items.Count == 1 && subRes.Items.All(x => (int)x.ResultCode == 1);
            results.Add(new DiagnosticCheckItem(
                "MQTT Topic ACL",
                ackAllowed ? "PASS" : "FAIL",
                ackAllowed ? $"已核准訂閱 {root}/ack (QoS 1)" : $"Topic ACL 拒絕訂閱 {root}/ack（請在 SODA 執行 ACL Reconcile）"));

            await mqtt.DisconnectAsync(new MqttClientDisconnectOptions(), token);
        }
        catch (Exception ex)
        {
            results.Add(new DiagnosticCheckItem("MQTT Authentication / ACL", "FAIL", $"{ex.GetType().Name} · {ex.Message}"));
            return results;
        }

        // 6. Inventory / Heartbeat & SODA Application ACK separation
        var link = MqttTransport.ManagedStatus;
        results.Add(new DiagnosticCheckItem(
            "Inventory / Heartbeat",
            link.Phase == "ready" ? "PASS" : "INFO",
            $"目前執行狀態：{link.Phase}（啟動收集後每 30 秒回報 Heartbeat）"));

        results.Add(new DiagnosticCheckItem(
            "SODA Application ACK",
            link.LastAckUtc.HasValue ? "PASS" : "INFO",
            link.LastAckUtc.HasValue
                ? $"最近收到 SODA 入庫 ACK：{link.LastAckUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
                : "Broker 已接受連線，但尚未驗證 SODA Worker 入庫 ACK（請啟動收集並以測試掃碼確認）"));

        return results;
    }
}
