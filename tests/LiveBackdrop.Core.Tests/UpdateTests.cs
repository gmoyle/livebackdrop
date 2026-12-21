using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using LiveBackdrop.Core.Updates;

namespace LiveBackdrop.Core.Tests;

public class UpdateTests
{
    private static string Release(string tag, bool prerelease = false, bool withSha = true) => $$"""
        {"tag_name":"{{tag}}","draft":false,"prerelease":{{(prerelease ? "true" : "false")}},
         "html_url":"https://github.com/gmoyle/livebackdrop/releases/tag/{{tag}}","body":"Notes",
         "assets":[
           {"name":"LiveBackdrop-{{tag}}-win-x64.zip","browser_download_url":"https://dl/zip"},
           {"name":"LiveBackdrop-{{tag}}-osx-arm64.zip","browser_download_url":"https://dl/zip"}
           {{(withSha ? $",{{\"name\":\"LiveBackdrop-{tag}-win-x64.zip.sha256\",\"browser_download_url\":\"https://dl/sha\"}},{{\"name\":\"LiveBackdrop-{tag}-osx-arm64.zip.sha256\",\"browser_download_url\":\"https://dl/sha\"}}" : "")}}
         ]}
        """;

    /// <summary>Serves canned answers by URL.</summary>
    private sealed class Fake : HttpMessageHandler
    {
        public readonly Dictionary<string, byte[]> Answers = new();
        public readonly List<HttpRequestMessage> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            var url = request.RequestUri!.ToString();
            return Task.FromResult(Answers.TryGetValue(url, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private const string Latest = "https://api.github.com/repos/gmoyle/livebackdrop/releases/latest";

    [Fact]
    public async Task Offers_only_a_newer_full_release()
    {
        var fake = new Fake();
        var checker = new UpdateChecker(new HttpClient(fake), new Version(0, 4, 0));
        fake.Answers[Latest] = System.Text.Encoding.UTF8.GetBytes(Release("v0.5.0"));
        var u = await checker.CheckAsync();
        Assert.NotNull(u);
        Assert.Equal(new Version(0, 5, 0), u!.Version);
        Assert.Equal("https://dl/zip", u.ZipUrl);
        Assert.Equal("https://dl/sha", u.Sha256Url);
        // Anonymous: just a product User-Agent.
        Assert.Equal("LiveBackdrop/0.4.0", fake.Requests[0].Headers.UserAgent.ToString());
        Assert.Null(fake.Requests[0].Headers.Authorization);

        fake.Answers[Latest] = System.Text.Encoding.UTF8.GetBytes(Release("v0.4.0"));
        Assert.Null(await checker.CheckAsync());   // same version
        fake.Answers[Latest] = System.Text.Encoding.UTF8.GetBytes(Release("v0.3.9"));
        Assert.Null(await checker.CheckAsync());   // older
        fake.Answers.Remove(Latest);
        Assert.Null(await checker.CheckAsync());   // no release at all yet

        Assert.Null(UpdateChecker.Parse(Release("v0.6.0", prerelease: true), "-win-x64.zip"));
        Assert.False(UpdateChecker.TryParseVersion("v0.6.0-beta.1", out _));
        Assert.True(UpdateChecker.TryParseVersion("1.2", out var v) && v == new Version(1, 2, 0));
    }

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files)
            {
                using var w = new StreamWriter(z.CreateEntry(name).Open());
                w.Write(text);
            }
        return ms.ToArray();
    }

    [Fact]
    public async Task Downloads_verifies_and_unpacks()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lb-upd-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var zip = Zip(("LiveBackdrop/LiveBackdrop.exe", "new exe"), ("LiveBackdrop/runtimes/x.dll", "dll"));
            var hash = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
            var fake = new Fake();
            fake.Answers["https://dl/zip"] = zip;
            fake.Answers["https://dl/sha"] = System.Text.Encoding.UTF8.GetBytes($"{hash}  LiveBackdrop-v0.5.0-win-x64.zip");
            var checker = new UpdateChecker(new HttpClient(fake), new Version(0, 4, 0));
            var u = UpdateChecker.Parse(Release("v0.5.0"), "-win-x64.zip")!;

            var folder = await checker.DownloadAsync(u, dir);
            Assert.Equal("new exe", File.ReadAllText(Path.Combine(folder, "LiveBackdrop.exe")));
            Assert.True(File.Exists(Path.Combine(folder, "runtimes", "x.dll")));

            // A tampered download is refused and removed.
            fake.Answers["https://dl/zip"] = Zip(("LiveBackdrop/LiveBackdrop.exe", "evil"));
            await Assert.ThrowsAsync<InvalidDataException>(() => checker.DownloadAsync(u, dir));
            Assert.Empty(Directory.GetFiles(dir, "*.zip"));
            // So is one without a checksum.
            await Assert.ThrowsAsync<InvalidDataException>(() => checker.DownloadAsync(UpdateChecker.Parse(Release("v0.5.0", withSha: false), "-win-x64.zip")!, dir));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Installs_over_the_old_copy()
    {
        var root = Path.Combine(Path.GetTempPath(), "lb-inst-" + Guid.NewGuid().ToString("N")[..8]);
        var src = Path.Combine(root, "new");
        var dst = Path.Combine(root, "app");
        try
        {
            Directory.CreateDirectory(Path.Combine(src, "sub"));
            Directory.CreateDirectory(dst);
            File.WriteAllText(Path.Combine(src, "LiveBackdrop.exe"), "v2");
            File.WriteAllText(Path.Combine(src, "sub", "a.dll"), "a2");
            File.WriteAllText(Path.Combine(dst, "LiveBackdrop.exe"), "v1");
            File.WriteAllText(Path.Combine(dst, "keep.txt"), "mine");

            UpdateInstaller.Apply(src, dst);
            Assert.Equal("v2", File.ReadAllText(Path.Combine(dst, "LiveBackdrop.exe")));
            Assert.Equal("a2", File.ReadAllText(Path.Combine(dst, "sub", "a.dll")));
            Assert.Equal("mine", File.ReadAllText(Path.Combine(dst, "keep.txt")));
            Assert.Throws<ArgumentException>(() => UpdateInstaller.Apply(dst, dst));

            File.WriteAllText(Path.Combine(dst, "LiveBackdropCam64.dll" + UpdateInstaller.OldSuffix), "old driver");
            UpdateInstaller.CleanUp(dst);
            Assert.Empty(Directory.GetFiles(dst, "*" + UpdateInstaller.OldSuffix + "*"));
            Assert.True(UpdateInstaller.CanWrite(dst));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void Reads_checksum_files()
    {
        var h = new string('a', 64);
        Assert.Equal(h, UpdateChecker.ParseSha256(h.ToUpperInvariant() + "  file.zip\n"));
        Assert.Throws<InvalidDataException>(() => UpdateChecker.ParseSha256("nope"));
    }
}
