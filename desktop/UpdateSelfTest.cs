using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace HF811Collector.Desktop;

internal static class UpdateSelfTest
{
    internal static void Run()
    {
        if (ReleaseUpdater.ResolveMode(null, "stable", true) != UpdateMode.Startup ||
            ReleaseUpdater.ResolveMode(null, "test", true) != UpdateMode.Manual ||
            ReleaseUpdater.ResolveMode("Manual", "stable", true) != UpdateMode.Manual ||
            ReleaseUpdater.ResolveMode("Startup", "stable", false) != UpdateMode.Startup ||
            ReleaseUpdater.ResolveMode("OnExit", "stable", false) != UpdateMode.Notify)
            throw new Exception("Unexpected startup update policy");
        byte[] sample = "test setup bytes"u8.ToArray();
        string hash = Convert.ToHexString(SHA256.HashData(sample));
        StableRelease Read(string version, string digest, long size) => StableRelease.Parse(
            JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, version, sha256 = digest, size }));
        static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Unsafe update was accepted");
        }
        foreach (var value in new[] { "2.0", "v2.0.0", "2.0.0-beta", "3.0.0.1", "../3.0.0", "3.00.0" })
            Reject(() => Read(value, hash, 99));
        Reject(() => Read("3.0.1", "bad", 99));
        Reject(() => Read("3.0.1", hash, 268435457));
        string dir = Directory.CreateTempSubdirectory("dc-update-test-").FullName;
        string dest = Path.Combine(dir, "setup.bin");
        var good = Read("999.0.0", hash.ToLowerInvariant(), sample.Length);
        void Stage(byte[] bytes, StableRelease release)
        {
            using var data = new MemoryStream(bytes);
            ReleaseUpdater.StageAsync(data, dest, release, null, default).GetAwaiter().GetResult();
        }
        try
        {
            TestSources(dir, Reject);
            File.WriteAllText(dest, "prior");
            Reject(() => Stage(sample, good with { Version = StableRelease.Current }));
            Reject(() => Stage(sample, good with { Version = new Version(1, 0, 0) }));
            Reject(() => Stage(sample, good with { Sha256 = new string('0', 64) }));
            Reject(() => Stage(sample[..^1], good));
            Reject(() => Stage(sample, good with { Size = 1 }));
            if (File.ReadAllText(dest) != "prior" || Directory.GetFiles(dir).Length != 1)
                throw new Exception("Failed update replaced a good payload or left temporary files");
            Stage(sample, good);
            if (!File.ReadAllBytes(dest).SequenceEqual(sample)) throw new Exception("Update staging failed");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private sealed class FakeTransport(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(respond(request));
    }

    private static void TestSources(string dir, Action<Action> reject)
    {
        const string server = "https://git.example.test:8443/git";
        const string repo = "smt/collector";
        const string attachment = server + "/attachments/22222222-2222-2222-2222-222222222222";
        var path = Path.Combine(dir, "source.json");
        var source = new UpdateSource("gitea", server, repo, "test");
        if (UpdateSource.Load(path) != null) throw new Exception("Missing configuration must disable updates");
        reject(() => (source with { Provider = "other" }).Validate());
        foreach (var invalid in new[] { "http://git.test", "https://user@git.test", server + "?x=1",
            server + "/../evil", server + "/%2f", server + "#frag" })
            reject(() => (source with { Server = invalid }).Validate());
        reject(() => (source with { Repository = "smt/.." }).Validate());
        reject(() => (source with { Channel = "latest" }).Validate());
        reject(() => (source with { CaFile = "no-ca" }).Validate());
        source = source.WithToken("test-read-secret");
        source.Save(path);
        if (File.ReadAllText(path).Contains("test-read-secret") || UpdateSource.Load(path) != source)
            throw new Exception("Gitea token persisted incorrectly");
        try
        {
            (source with { Server = "https://other.test" }).ReadToken();
            throw new Exception("Token crossed endpoints");
        }
        catch (CryptographicException) { }
        File.WriteAllText(path, "{}");
        reject(() => UpdateSource.Load(path));
        File.Delete(path);

        byte[] setup = "MZtest"u8.ToArray();
        string digest = Convert.ToHexString(SHA256.HashData(setup));
        static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
            { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(value)) };
        void Probe(string channel, string url, string? redirect = null, int size = 6, bool draft = false, string? uuid = null)
        {
            int calls = 0;
            var transport = new FakeTransport(request =>
            {
                var address = request.RequestUri!.AbsoluteUri;
                var auth = request.Headers.Authorization;
                if (++calls <= 2 && (auth?.Scheme != "token" || auth.Parameter != "test-read-secret"))
                    throw new Exception("Missing API auth");
                if (address == $"{server}/api/v1/repos/{repo}/contents/updates/{channel}.json?ref={channel}-updates")
                {
                    var data = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, version = "999.0.0", size = setup.Length, sha256 = digest });
                    return Json(new { path = $"updates/{channel}.json", encoding = "base64", content = Convert.ToBase64String(data) });
                }
                if (address == $"{server}/api/v1/repos/{repo}/releases/tags/v999.0.0")
                    return Json(new { tag_name = "v999.0.0", draft,
                        assets = new[] { new { name = StableRelease.Asset, size, uuid, browser_download_url = url } } });
                if (address != attachment || auth?.Scheme != "Basic")
                    throw new Exception("Unexpected asset request");
                if (redirect != null)
                    return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri(redirect) } };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(setup) };
            });
            using var client = new UpdateClient(source with { Channel = channel }, transport);
            var release = client.CheckAsync(default, probe: true).GetAwaiter().GetResult();
            if (calls != 3 || release.Sha256 != digest) throw new Exception("Probe failed");
        }
        Probe("test", attachment);
        Probe("stable", attachment);
        Probe("test", "http://internal:3000/attachments/ignored", uuid: attachment.Split('/')[^1]);
        reject(() => Probe("test", attachment, uuid: "../unsafe"));
        reject(() => Probe("test", attachment, size: 42));
        reject(() => Probe("test", attachment, draft: true));
        foreach (var bad in new[] { attachment.Replace(":8443", ""), attachment.Replace("/git/", "/other/"),
            attachment.Replace("git.example.test", "evil.test"), attachment + "?token=x", "https://other.example.test/a" })
        {
            reject(() => Probe("test", bad));
            reject(() => Probe("stable", attachment, bad));
        }
    }
}
