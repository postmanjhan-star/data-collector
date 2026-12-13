using System.Security.Cryptography;
using System.Text.Json;

namespace HF811Collector.Desktop;

internal static class UpdateSelfTest
{
    internal static void Run()
    {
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
        foreach (var url in new[] { "http://release-assets.githubusercontent.com", "https://release-assets.githubusercontent.com.evil.test/",
            "https://github.com/", "https://example.org@objects.githubusercontent.com/", "https://objects.githubusercontent.com:90/" })
            if (ReleaseUpdater.AllowedRedirect(new Uri(url))) throw new Exception("Unsafe redirect");
        if (!ReleaseUpdater.AllowedRedirect(new Uri("https://release-assets.githubusercontent.com/a")))
            throw new Exception("Expected release asset host");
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
}
