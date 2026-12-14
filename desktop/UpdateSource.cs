using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HF811Collector.Desktop;

internal sealed record UpdateSource(string Provider, string Server, string Repository, string Channel,
    string CaFile = "", string Fingerprint = "", string ProtectedToken = "")
{
    internal string Label => $"Gitea {(Channel == "test" ? "測試版" : "穩定版")} · {Server}/{Repository}";
    internal string Releases => $"{Server}/{Repository}/releases";
    internal string Api => $"{Server}/api/v1/repos/{Repository}";
    internal string Feed => $"{Api}/contents/updates/{Channel}.json?ref={Channel}-updates";

    // Bind saved credentials to the endpoint and TLS trust settings, never to a manifest URL.
    private byte[] Entropy => Encoding.UTF8.GetBytes($"Collector.Gitea\n{Server}\n{Repository}\n{CaFile}\n{Fingerprint}");

    internal UpdateSource WithToken(string token)
    {
        Validate();
        if (!Regex.IsMatch(token, @"\A[A-Za-z0-9._~-]+\z"))
            throw new InvalidDataException("Gitea 權杖格式錯誤。");
        byte[] raw = Encoding.UTF8.GetBytes(token);
        try
        {
            return this with { ProtectedToken = Convert.ToBase64String(
                ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser)) };
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    internal string ReadToken()
    {
        byte[] raw = ProtectedData.Unprotect(Convert.FromBase64String(ProtectedToken), Entropy,
            DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(raw); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    internal void Validate()
    {
        if (Provider != "gitea" || Channel is not ("test" or "stable") ||
            !Uri.TryCreate(Server, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || uri.Port == 0 ||
            Server.EndsWith('/') || Server.Contains('\\') || Server.Any(char.IsWhiteSpace) ||
            !Regex.IsMatch(Server, @"\Ahttps://[^/?#@%]+(?:/[A-Za-z0-9._~-]+)*\z") ||
            Server.Split('/').Any(s => s is "." or "..") ||
            Repository is null || !Regex.IsMatch(Repository, @"\A[A-Za-z0-9_-][A-Za-z0-9_.-]*/[A-Za-z0-9_-][A-Za-z0-9_.-]*\z") ||
            CaFile is null || Fingerprint is null || ProtectedToken is null)
            throw new InvalidDataException("請確認 Gitea HTTPS 網址、專案（owner/repo）與通道。");
        if (CaFile != "" || Fingerprint != "")
        {
            if (!Path.IsPathFullyQualified(CaFile) || !Regex.IsMatch(Fingerprint, @"\A[A-F0-9]{64}\z"))
                throw new InvalidDataException("請填寫 CA 檔案完整路徑及 SHA-256 指紋。");
            TlsTrustValidator.CheckApprovedRoot(CaFile, Fingerprint);
        }
    }

    internal static UpdateSource? Load(string path)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var source = JsonSerializer.Deserialize<UpdateSource>(bytes,
                new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow })
                ?? throw new InvalidDataException("更新來源設定空白。");
        source.Validate();
        return source;
    }

    internal void Save(string path)
    {
        Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicConfigFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(this));
    }
}
