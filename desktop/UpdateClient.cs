using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HF811Collector.Desktop;

internal sealed class UpdateClient : IDisposable
{
    private readonly UpdateSource source;
    private readonly HttpClient client;

    internal UpdateClient(UpdateSource source, HttpMessageHandler? transport = null)
    {
        source.Validate();
        this.source = source;
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        if (source.CaFile != "")
            handler.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
                TlsTrustValidator.ValidateServerCertificate(cert, chain, errors, source.CaFile, source.Fingerprint);
        client = new HttpClient(transport ?? handler) { Timeout = TimeSpan.FromSeconds(30) };
        if (transport != null) handler.Dispose();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SMT-Data-Collector/" + StableRelease.Current);
    }

    public void Dispose() => client.Dispose();

    private bool AllowedAttachment(Uri uri, Version version)
    {
        if (!uri.IsAbsoluteUri || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "") return false;
        string url = uri.AbsoluteUri;
        string root = new Uri(source.Server + "/").AbsoluteUri;
        if (!url.StartsWith(root, StringComparison.Ordinal)) return false;
        string path = url[root.Length..];
        return path == $"{source.Repository}/releases/download/v{version}/{StableRelease.Asset}" ||
            Regex.IsMatch(path, @"\A(?:" + Regex.Escape(source.Repository) +
                @"/(?:releases/)?)?attachments/[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\z");
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken ct, Version? asset = null)
    {
        for (int hops = 0; hops < 4; hops++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (asset != null && !AllowedAttachment(uri, asset))
                throw new InvalidDataException("拒絕未知的 Gitea 附件網址，請確認 ROOT_URL。");
            if (source.ProtectedToken != "")
            {
                string token = source.ReadToken();
                request.Headers.Authorization = asset == null ? new AuthenticationHeaderValue("token", token)
                    : new AuthenticationHeaderValue("Basic",
                        Convert.ToBase64String(Encoding.UTF8.GetBytes(token + ":x-oauth-basic")));
            }
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if (asset != null && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                    response.Headers.Location is { } location)
                {
                    var next = new Uri(uri, location);
                    if (AllowedAttachment(next, asset))
                    {
                        uri = next;
                        continue;
                    }
                    throw new InvalidDataException("拒絕未核准的下載重新導向。");
                }
                throw new InvalidDataException($"更新伺服器回應 HTTP {(int)response.StatusCode}，請檢查專案、通道與讀取權限。");
            }
        }
        throw new InvalidDataException("下載重新導向次數過多。");
    }

    private async Task<byte[]> ReadAsync(string url, int limit, CancellationToken ct)
    {
        using var response = await GetAsync(new Uri(url), ct).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(limit, ct).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    internal async Task<StableRelease> CheckAsync(CancellationToken ct, bool probe = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        byte[] data = await ReadAsync(source.Feed, 32768, token).ConfigureAwait(false);
        using var file = JsonDocument.Parse(data);
        var root = file.RootElement;
        if (root.GetProperty("encoding").GetString() != "base64" ||
            root.GetProperty("path").GetString() != $"updates/{source.Channel}.json")
            throw new InvalidDataException("Gitea 通道檔案不符。");
        data = Convert.FromBase64String(root.GetProperty("content").GetString()!);
        if (data.Length > 8192) throw new InvalidDataException("發布資訊過大。");
        var release = StableRelease.Parse(data);
        if (probe)
        {
            using var response = await OpenInstallerAsync(release, token).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var header = new byte[2];
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            if (!header.AsSpan().SequenceEqual("MZ"u8)) throw new InvalidDataException("無法讀取安裝檔，請檢查權限。");
        }
        return release;
    }

    internal async Task<HttpResponseMessage> OpenInstallerAsync(StableRelease release, CancellationToken ct)
    {
        string tag = $"v{release.Version}";
        string url;
        using var metadata = JsonDocument.Parse(await ReadAsync($"{source.Api}/releases/tags/{tag}", 524288, ct).ConfigureAwait(false));
        var root = metadata.RootElement;
        var matches = root.GetProperty("assets").EnumerateArray()
            .Where(a => a.GetProperty("name").GetString() == StableRelease.Asset).ToArray();
        if (root.GetProperty("tag_name").GetString() != tag || root.GetProperty("draft").GetBoolean() ||
            matches.Length != 1 || matches[0].GetProperty("size").GetInt64() != release.Size)
            throw new InvalidDataException("Gitea 版本或附件與通道不符。");
        // Gitea 1.25 can advertise its internal HTTP ROOT_URL behind a TLS proxy.
        // Use the release asset UUID at the configured HTTPS origin, never the backend host.
        if (matches[0].TryGetProperty("uuid", out var uuid) && uuid.ValueKind != JsonValueKind.Null)
        {
            if (!Guid.TryParseExact(uuid.GetString(), "D", out var id) || id == Guid.Empty)
                throw new InvalidDataException("Gitea 附件 UUID 無效。");
            url = $"{source.Server}/attachments/{id:D}";
        }
        else url = matches[0].GetProperty("browser_download_url").GetString()!;
        var response = await GetAsync(new Uri(url), ct, release.Version).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != release.Size)
        {
            response.Dispose();
            throw new InvalidDataException("安裝檔大小不符。");
        }
        return response;
    }
}
