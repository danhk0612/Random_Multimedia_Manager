using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RandomMultimediaManager.App.Updates;

internal static class GitHubUpdateVerification
{
    private const string Api = "https://api.github.com/repos/" + ProductRelease.Repository + "/releases?per_page=100";
    private const string Site = "https://github.com/" + ProductRelease.Repository + "/releases/";
    private const string Future = "v91.0.1-preview.10";
    private const string AssetUrl = Site + "download/" + Future + "/" + ProductRelease.Installer;
    private const string AssetCdn = "https://release-assets.githubusercontent.com/github-production-release-asset/test";
    private static readonly byte[] Payload = Enumerable.Range(0, 140003).Select(n => (byte)n).ToArray();
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Payload));

    // No credentials, real network, application settings, or executable content in this suite.
    private sealed class Handler : HttpMessageHandler
    {
        internal Func<HttpRequestMessage, HttpResponseMessage> Respond = _ => throw new Exception("Unexpected request");
        internal readonly List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            Check(request.Method == HttpMethod.Get && request.Headers.Authorization is null &&
                !request.Headers.Contains("Cookie") && request.Headers.UserAgent.Count > 0, "public request only");
            if (url == Api) Check(request.Headers.GetValues("X-GitHub-Api-Version").Single() == "2026-03-10",
                "release API version");
            return Task.FromResult(Respond(request));
        }
    }

    private sealed class Progress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("GitHub update test: " + message);
    }

    private static async Task ExpectFailure(Func<Task> action, bool cancelled = false)
    {
        try { await action(); }
        catch (OperationCanceledException) when (cancelled) { return; }
        catch (InvalidOperationException ex) when (!cancelled)
        {
            Check(!ex.Message.Contains("https://") && !ex.Message.Contains("private-error") &&
                ex.InnerException is null, "safe error message");
            return;
        }
        throw new Exception("Expected failure, cancellation=" + cancelled);
    }

    private static object Installer(string state = "uploaded", string url = AssetUrl,
        string? digest = null, long? size = null, string name = ProductRelease.Installer) =>
        new { name, state, browser_download_url = url, digest = digest ?? "sha256:" + Hash, size = size ?? Payload.Length };

    private static object Release(string tag, bool draft = false, string body = "", object[]? assets = null,
        string? page = null) => new
    {
        tag_name = tag, prerelease = tag.Contains("-preview."), draft, body, assets = assets ?? [],
        html_url = page ?? Site + "tag/" + tag
    };

    private static HttpResponseMessage Metadata(params object[] entries) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(entries)) };

    private static HttpResponseMessage Data(byte[] bytes, bool chunked = false)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        if (chunked) response.Content.Headers.ContentLength = null;
        return response;
    }

    private static HttpResponseMessage Redirect(string redirect) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(redirect, UriKind.RelativeOrAbsolute) }
    };

    public static async Task Run()
    {
        var root = Directory.CreateTempSubdirectory("rmm-update-test-");
        try
        {
            var handler = new Handler();
            using var client = new HttpClient(handler);
            ProcessStartInfo? launch = null;
            var service = new GitHubUpdates(client, root, info =>
            {
                Check(launch is null, "single launch");
                launch = info;
                try
                {
                    using var write = File.Open(info.FileName, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    throw new Exception("Verified installer must remain read-locked across startup");
                }
                catch (IOException) { }
            });
            Task<UpdateOffer?> Read() => service.CheckAsync(CancellationToken.None);
            var noop = new Progress(_ => { });
            Task<string> Download(UpdateOffer candidate) => service.DownloadAsync(candidate, noop, CancellationToken.None);
            Task Start(UpdateOffer candidate, string path)
            {
                service.StartInstaller(candidate, path);
                return Task.CompletedTask;
            }

            handler.Respond = _ => Metadata(Release(ProductRelease.Tag), Release("v0.0.0"), Release("v99.9.9", draft: true),
                Release("v91.0"), Release("v091.0.1"), Release("v91.0.1-beta.1"), Release("v91.0.1-preview.005"),
                Release("v91.0.1-preview.2/extra"), Release("v91.0.1\n"), Release("v999999999999999.0.0"));
            Check(await Read() is null && handler.Requests.SequenceEqual([Api]), "ignore current, older, draft, malformed tags");
            handler.Respond = _ => Metadata(Release("v91.0.1"), Release(Future), Release("v90.9.9"));
            Check((await Read()) is { Tag: "v91.0.1", CanInstall: false }, "stable wins over matching preview");
            handler.Respond = _ => Metadata(Release("v90.9.9"), Release(Future, body: "한글\u0000\u202e" + new string('x', 4000)),
                Release("v91.0.1-preview.9"), Release("v9.99.9"));
            var source = (await Read())!;
            Check(source is { Tag: Future, CanInstall: false } && source.Notes.Length <= 3000 &&
                source.Notes.StartsWith("한글x") && source.ReleasePage.AbsoluteUri == Site + "tag/" + Future,
                "preview numbers, original release page, bounded plain text");
            int prior = handler.Requests.Count;
            await ExpectFailure(() => Download(source));
            Check(handler.Requests.Count == prior, "no download when only source is published");
            Console.WriteLine("PASS GitHub updates compare stable, preview, draft, older and malformed release tags");

            foreach (object[] assets in new object[][]
            {
                [Installer(), Installer()], [Installer(state: "new")], [Installer(name: "different.exe")],
                [Installer(url: "https://example.invalid/app.exe")], [Installer(url: AssetUrl + "?other=1")],
                [Installer(digest: "")], [Installer(digest: "sha256:abcd")], [Installer(digest: "sha1:" + Hash)],
                [Installer(size: -1)], [Installer(size: 0)], [Installer(size: 32L * 1024 * 1024 + 1)]
            })
            {
                handler.Respond = _ => Metadata(Release(Future, assets: assets));
                Check((await Read()) is { Tag: Future, CanInstall: false, Bytes: 0 }, "invalid installer metadata");
            }
            handler.Respond = _ => Metadata(Release(Future, page: "https://example.invalid", assets: [Installer()]));
            var wrongPage = (await Read())!;
            Check(!wrongPage.CanInstall && wrongPage.ReleasePage == source.ReleasePage, "fixed repository only");
            handler.Respond = _ => Metadata(Release(Future, assets: [Installer(), Installer(name: "source.zip")]));
            var offer = (await Read())!;
            Check(offer.CanInstall && offer.Bytes == Payload.Length && offer.Sha256 == Hash, "exact installer available");
            Console.WriteLine("PASS GitHub updates reject ambiguous, mismatched, oversized and unverified assets");

            handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.Forbidden);
            await ExpectFailure(Read);
            handler.Respond = _ => throw new HttpRequestException("private-error https://example.invalid");
            await ExpectFailure(Read);
            handler.Respond = _ => throw new TaskCanceledException("private-error");
            await ExpectFailure(Read);
            handler.Respond = _ => Data(Encoding.UTF8.GetBytes("{"));
            await ExpectFailure(Read);
            handler.Respond = _ => Data(new byte[4 * 1024 * 1024 + 1]);
            await ExpectFailure(Read);
            handler.Respond = _ => Redirect(AssetCdn);
            await ExpectFailure(Read);
            await ExpectFailure(() => service.CheckAsync(new CancellationToken(true)), cancelled: true);
            Console.WriteLine("PASS GitHub updates reject invalid, oversized, redirected, timed-out and cancelled metadata");

            foreach (string redirect in new[] { "http://release-assets.githubusercontent.com/test", "/test",
                "https://example.invalid/test", "https://objects.githubusercontent.com:444/test",
                "https://github.com/other/asset" })
            {
                prior = handler.Requests.Count;
                handler.Respond = _ => Redirect(redirect);
                await ExpectFailure(() => Download(offer));
                Check(handler.Requests.Count == prior + 1 && handler.Requests.Last() == AssetUrl, "blocked off-site redirect");
            }
            handler.Respond = _ => Redirect(AssetCdn);
            await ExpectFailure(() => Download(offer));
            handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.PartialContent);
            await ExpectFailure(() => Download(offer));
            handler.Respond = _ => Data(Payload[..^1]);
            await ExpectFailure(() => Download(offer));
            handler.Respond = _ => Data(Payload[..^1], chunked: true);
            await ExpectFailure(() => Download(offer));
            handler.Respond = _ => Data([.. Payload, 0], chunked: true);
            await ExpectFailure(() => Download(offer));
            handler.Respond = _ => Data(new byte[Payload.Length]);
            await ExpectFailure(() => Download(offer));
            handler.Respond = _ => Data(Payload);
            foreach (int threshold in new[] { 1, 100 })
            {
                using var cancel = new CancellationTokenSource();
                var progress = new Progress(p => { if (p >= threshold) cancel.Cancel(); });
                await ExpectFailure(() => service.DownloadAsync(offer, progress, cancel.Token), cancelled: true);
            }
            Check(!root.EnumerateFileSystemInfos().Any() && launch is null, "no remaining partial or cancelled files");
            Console.WriteLine("PASS GitHub updates enforce HTTPS asset host, complete response, SHA-256, byte limit and cancellation");

            handler.Respond = req => req.RequestUri!.AbsoluteUri == AssetUrl ? Redirect(AssetCdn) :
                req.RequestUri.AbsoluteUri == AssetCdn ? Data(Payload, chunked: true) : throw new Exception("Unexpected request");
            var reported = new List<int>();
            var path = await service.DownloadAsync(offer, new Progress(n =>
            {
                if (n < 100) Check(!root.EnumerateFiles("*.exe", SearchOption.AllDirectories).Any(), "no partial executable");
                reported.Add(n);
            }), CancellationToken.None);
            Check(reported.Count > 1 && reported[^1] == 100 && reported.SequenceEqual(reported.Distinct().Order()) &&
                File.ReadAllBytes(path).SequenceEqual(Payload), "complete verified download");
            await ExpectFailure(() => Start(offer with { Tag = "v92.0.0" }, path));
            await ExpectFailure(() => Start(offer, path + ".different"));
            File.WriteAllBytes(path, new byte[Payload.Length]);
            await ExpectFailure(() => Start(offer, path));
            Check(launch is null && File.ReadAllBytes(path).SequenceEqual(new byte[Payload.Length]),
                "reject a changed file without removing replacement data");
            DeleteFixture(path);
            path = await Download(offer);
            service.DiscardInstaller(offer, path + ".different");
            service.DiscardInstaller(offer with { Tag = "v92.0.0" }, path);
            Check(File.Exists(path), "unmatched discard keeps the verified download");
            service.DiscardInstaller(offer, path);
            service.DiscardInstaller(offer, path);
            Check(!File.Exists(path) && !root.EnumerateFileSystemInfos().Any(), "discard clears only the pending download");
            await ExpectFailure(() => Start(offer, path));
            Console.WriteLine("PASS GitHub updates discard matching staged download without affecting other paths");
            path = await Download(offer);
            await Start(offer, path);
            Check(launch is { UseShellExecute: false, Arguments.Length: 0, ArgumentList.Count: 0 } &&
                launch.FileName == path && launch.WorkingDirectory == Path.GetDirectoryName(path), "only verified local setup");
            await ExpectFailure(() => Start(offer, path));
            service.DiscardInstaller(offer, path);
            Check(File.Exists(path), "a started installer cannot be discarded");
            Console.WriteLine("PASS GitHub updates recheck locked installer, deny tampering and invoke a fake launcher exactly once");

            var next = new GitHubUpdates(client, root, _ => throw new Exception("Unexpected launch"));
            handler.Respond = req => req.RequestUri!.AbsoluteUri == Api ? Metadata() : Data(Payload);
            Task<UpdateOffer?> Recheck() => next.CheckAsync(CancellationToken.None);
            using (File.OpenRead(path))
            {
                await Recheck();
                Check(File.Exists(path), "do not remove an in-use installer");
            }
            await Recheck();
            Check(!Directory.Exists(Path.GetDirectoryName(path)), "next check retires a verified installer after exit");

            path = await Download(offer);
            await Read();
            Check(File.Exists(path), "keep pending installer on repeat check");
            string extra = Path.Combine(Path.GetDirectoryName(path)!, "keep.txt");
            File.WriteAllText(extra, "preserve");
            service.DiscardInstaller(offer, path);
            await Recheck();
            Check(File.Exists(path) && File.ReadAllText(extra) == "preserve", "leave non-exclusive folders intact");
            File.Delete(extra);
            File.WriteAllBytes(path, new byte[Payload.Length]);
            await Recheck();
            Check(File.Exists(path), "keep a replaced installer on restart");
            DeleteFixture(path);
            Console.WriteLine("PASS GitHub updates recover verified leftovers while preserving locked, pending and replaced files");

            string unrelated = Path.Combine(root.CreateSubdirectory("other").FullName, ProductRelease.Installer);
            string otherName = Path.Combine(root.CreateSubdirectory($"{Guid.NewGuid():N}-{Hash}").FullName, "another.exe");
            File.WriteAllBytes(unrelated, Payload);
            File.WriteAllBytes(otherName, Payload);
            await Recheck();
            Check(File.Exists(unrelated) && File.Exists(otherName), "preserve unknown folders and file names");
            string link = Path.Combine(root.FullName, $"{Guid.NewGuid():N}-{Hash}");
            try { Directory.CreateSymbolicLink(link, Path.GetDirectoryName(unrelated)!); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                Console.WriteLine("SKIP GitHub updates symbolic link creation unavailable");
            }
            if (Directory.Exists(link))
            {
                var fileFolder = root.CreateSubdirectory($"{Guid.NewGuid():N}-{Hash}");
                string fileLink = Path.Combine(fileFolder.FullName, ProductRelease.Installer);
                File.CreateSymbolicLink(fileLink, unrelated);
                await Recheck();
                Check(File.Exists(unrelated) && Directory.Exists(link) && File.Exists(fileLink),
                    "never follow a linked installer directory or file");
                File.Delete(fileLink);
                fileFolder.Delete();

                string nested = Path.Combine(Path.GetDirectoryName(unrelated)!, $"{Guid.NewGuid():N}-{Hash}");
                string outside = Path.Combine(Directory.CreateDirectory(nested).FullName, ProductRelease.Installer);
                File.WriteAllBytes(outside, Payload);
                var redirected = new GitHubUpdates(client, new DirectoryInfo(link), _ => throw new Exception("Unexpected launch"));
                await redirected.CheckAsync(CancellationToken.None);
                await ExpectFailure(() => redirected.DownloadAsync(offer, noop, CancellationToken.None));
                Check(File.Exists(outside), "reject a redirected root for cleanup and download");
                DeleteFixture(outside);
                Directory.Delete(link);
                Console.WriteLine("PASS GitHub updates skip reparse points");
            }
            DeleteFixture(unrelated);
            DeleteFixture(otherName);
            Check(!root.EnumerateFileSystemInfos().Any(), "test root restored");
            Console.WriteLine("PASS GitHub updates keep other folders and names");
        }
        finally { if (!root.EnumerateFileSystemInfos().Any()) root.Delete(); }
    }

    private static void DeleteFixture(string path)
    {
        File.Delete(path);
        Directory.Delete(Path.GetDirectoryName(path)!);
    }
}
