using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HF811Collector.Desktop;

// The promotion branch is the trust root, separate from replaceable release assets.
// Neither a broker message nor a deployment profile can supply a URL or command.
internal sealed record StableRelease(Version Version, string Sha256, long Size)
{
    internal const string Repository = "postmanjhan-star/data-collector";
    internal const string Asset = "HF811Collector-win-x64-Setup.exe";
    internal const string Feed = "https://raw.githubusercontent.com/" + Repository + "/stable-updates/updates/stable.json";
    internal string Page => $"https://github.com/{Repository}/releases/tag/v{Version}";
    internal string Download => $"https://github.com/{Repository}/releases/download/v{Version}/{Asset}";
    internal static readonly Version Current = new(typeof(StableRelease).Assembly.GetName().Version!.ToString(3));

    internal static StableRelease Parse(byte[] data)
    {
        using var document = JsonDocument.Parse(data);
        var root = document.RootElement;
        string? version = root.GetProperty("version").GetString();
        string? hash = root.GetProperty("sha256").GetString();
        long size = root.GetProperty("size").GetInt64();
        if (root.GetProperty("schema").GetInt32() != 1 ||
            !System.Version.TryParse(version, out var parsed) || parsed.Build < 0 ||
            parsed.Revision != -1 || version != parsed.ToString() ||
            hash is null || !Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z") ||
            size is <= 0 or > 268435456)
            throw new InvalidDataException("發布資訊無效，已取消更新。");
        return new(parsed, hash.ToUpperInvariant(), size);
    }
}

internal enum UpdateMode { Manual, Notify, OnExit }

internal static class ReleaseUpdater
{
    private static readonly string Folder = Path.Combine(Path.GetDirectoryName(ConfigFile.PathName)!, "updates");
    private static string PolicyPath => Path.Combine(Folder, "mode.txt");
    internal static string LastAttempt => Path.Combine(Folder, "last-attempt.txt");
    private static string CachedInstaller => Path.Combine(Folder, StableRelease.Asset);
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(30) };

    internal static bool SupportsInPlace
    {
        get
        {
            // Only upgrade the known, unprivileged, default Inno installation in place.
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "HF811Collector");
            if (!Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(expected, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(Path.Combine(expected, "unins000.exe"))) return false;
            using var identity = WindowsIdentity.GetCurrent();
            return !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    internal static UpdateMode LoadMode()
    {
        try
        {
            return File.ReadAllText(PolicyPath).Trim() switch
            {
                "Notify" => UpdateMode.Notify,
                "OnExit" => SupportsInPlace ? UpdateMode.OnExit : UpdateMode.Notify,
                _ => UpdateMode.Manual
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return UpdateMode.Manual; }
    }

    internal static void SaveMode(UpdateMode mode)
    {
        Directory.CreateDirectory(Folder);
        AtomicConfigFile.Write(PolicyPath, System.Text.Encoding.ASCII.GetBytes(mode.ToString()));
    }

    private static async Task<HttpResponseMessage> GetAsync(string url, bool asset, CancellationToken ct)
    {
        Uri uri = new(url);
        for (int hops = 0; hops < 4; hops++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("SMT-Data-Collector/" + StableRelease.Current);
            var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if (asset && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                    response.Headers.Location is { } next && AllowedRedirect(next))
                {
                    uri = next;
                    continue;
                }
                throw new HttpRequestException($"GitHub 回應 {(int)response.StatusCode}，請檢查網路或稍後重試。");
            }
        }
        throw new InvalidDataException("下載重新導向次數過多。");
    }

    internal static bool AllowedRedirect(Uri url) => url.IsAbsoluteUri && url.Scheme == "https" &&
        url.IsDefaultPort && url.UserInfo == "" && url.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    internal static async Task<StableRelease> CheckAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var response = await GetAsync(StableRelease.Feed, false, timeout.Token).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(8192, timeout.Token).ConfigureAwait(false);
        return StableRelease.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
    }

    private static FileStream OpenVerified(string path, StableRelease release)
    {
        var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (release.Version <= StableRelease.Current || file.Length != release.Size ||
                Convert.ToHexString(SHA256.HashData(file)) != release.Sha256)
                throw new InvalidDataException("版本、檔案大小或 SHA-256 不符，已取消更新。");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    internal static async Task StageAsync(Stream data, string destination, StableRelease release,
        IProgress<int>? progress, CancellationToken ct)
    {
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                byte[] buffer = new byte[81920];
                long total = 0;
                int previous = -1;
                int count;
                while ((count = await data.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
                {
                    total += count;
                    if (total > release.Size) throw new InvalidDataException("下載超出預期大小。");
                    await file.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                    int percent = (int)(100 * total / release.Size);
                    if (previous != percent) progress?.Report(previous = percent);
                }
            }
            ct.ThrowIfCancellationRequested();
            using (OpenVerified(temp, release)) { }
            File.Move(temp, destination, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static async Task DownloadAsync(StableRelease release, IProgress<int>? progress, CancellationToken ct)
    {
        if (!SupportsInPlace || release.Version <= StableRelease.Current) throw new InvalidOperationException("需由 IT 進行安裝。");
        Directory.CreateDirectory(Folder);
        if (File.Exists(CachedInstaller))
        {
            try { using var previous = OpenVerified(CachedInstaller, release); return; }
            catch (InvalidDataException) { File.Delete(CachedInstaller); }
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        using var response = await GetAsync(release.Download, true, timeout.Token).ConfigureAwait(false);
        await using var data = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        await StageAsync(data, CachedInstaller, release, progress, timeout.Token).ConfigureAwait(false);
    }

    // Called only after the main loop has closed and the GUI mutex is released.
    internal static void Launch(StableRelease release, bool reopen)
    {
        if (!SupportsInPlace) throw new InvalidOperationException("請使用一般權限或由 IT 更新。");
        using var file = OpenVerified(CachedInstaller, release);
        var start = new ProcessStartInfo(CachedInstaller) { UseShellExecute = false, WorkingDirectory = Folder };
        foreach (var arg in new[] { "/CURRENTUSER", "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART",
            "/NOCLOSEAPPLICATIONS", "/SP-", "/WAITFORCOLLECTOR=" + Environment.ProcessId,
            "/DIR=" + Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), "/LOG=" + Path.Combine(Folder, "install.log") })
            start.ArgumentList.Add(arg);
        if (reopen) start.ArgumentList.Add("/REOPEN=1");
        AtomicConfigFile.Write(LastAttempt, System.Text.Encoding.ASCII.GetBytes(release.Version.ToString()));
        using var process = Process.Start(start) ?? throw new IOException("無法啟動安裝程式。");
    }
}
