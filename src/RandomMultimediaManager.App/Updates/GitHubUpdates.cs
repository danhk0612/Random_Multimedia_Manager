using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RandomMultimediaManager.App.Updates;

internal sealed record UpdateOffer(string Tag, string Notes, Uri ReleasePage, long Bytes, string? Sha256)
{
    public bool CanInstall => Sha256 is not null;
}

internal interface IUpdateService
{
    Task<UpdateOffer?> CheckAsync(CancellationToken cancellationToken);
    Task<string> DownloadAsync(UpdateOffer offer, IProgress<int> percent, CancellationToken cancellationToken);
    void DiscardInstaller(UpdateOffer offer, string localPath);
    void StartInstaller(UpdateOffer offer, string localPath);
}

internal sealed class GitHubUpdates : IUpdateService
{
    private const string Repository = "https://github.com/" + ProductRelease.Repository;
    private const string Releases = "https://api.github.com/repos/" + ProductRelease.Repository + "/releases?per_page=100";
    private const int MaxMetadataBytes = 4 * 1024 * 1024;
    private const int MaxInstallerBytes = 32 * 1024 * 1024;
    private static readonly HttpClient SharedClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private readonly HttpClient client;
    private readonly DirectoryInfo updates;
    private readonly Action<ProcessStartInfo> start;
    private sealed record Downloaded(UpdateOffer Offer, string Path);
    private Downloaded? downloaded;

    internal GitHubUpdates() : this(SharedClient, new DirectoryInfo(Path.Combine(Path.GetTempPath(), "RMM-Updates")), null) { }

    internal GitHubUpdates(HttpClient client, DirectoryInfo updates, Action<ProcessStartInfo>? start)
    {
        this.client = client;
        this.updates = updates;
        this.start = start ?? Launch;
    }

    private static Uri Page(string tag) => new($"{Repository}/releases/tag/{tag}");
    private static Uri Asset(string tag) => new($"{Repository}/releases/download/{tag}/{ProductRelease.Installer}");

    private static string? Text(JsonElement value, string key) =>
        value.TryGetProperty(key, out var member) && member.ValueKind == JsonValueKind.String ? member.GetString() : null;

    private static string PlainNotes(string? body)
    {
        if (string.IsNullOrEmpty(body)) return "";
        var result = new StringBuilder();
        foreach (var rune in body.EnumerateRunes())
        {
            if (result.Length + rune.Utf16SequenceLength > 2999) { result.Append('…'); break; }
            if (rune.Value is '\r' or '\n' or '\t' ||
                !Rune.IsControl(rune) && Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.Format)
                result.Append(rune);
        }
        return result.ToString().Trim();
    }

    private static UpdateOffer ReadOffer(JsonElement release, string tag)
    {
        var link = new UpdateOffer(tag, PlainNotes(Text(release, "body")), Page(tag), 0, null);
        if (Text(release, "html_url") != link.ReleasePage.AbsoluteUri ||
            !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return link;
        var matches = assets.EnumerateArray().Where(asset => asset.ValueKind == JsonValueKind.Object &&
            Text(asset, "name") == ProductRelease.Installer).Take(2).ToArray();
        if (matches.Length != 1) return link;
        var file = matches[0];
        if (Text(file, "state") != "uploaded" || Text(file, "browser_download_url") != Asset(tag).AbsoluteUri ||
            Text(file, "digest") is not { } digest || !Regex.IsMatch(digest, @"\Asha256:[a-f0-9]{64}\z") ||
            !file.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number ||
            !size.TryGetInt64(out long bytes) || bytes is <= 0 or > MaxInstallerBytes) return link;
        return link with { Bytes = bytes, Sha256 = digest[7..] };
    }

    public async Task<UpdateOffer?> CheckAsync(CancellationToken cancellationToken)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await Task.Run(() => RemoveLeftovers(timer.Token), timer.Token).ConfigureAwait(false);
            using var response = await GetAsync(new Uri(Releases), true, timer.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxMetadataBytes)
                throw new InvalidDataException();
            await response.Content.LoadIntoBufferAsync(MaxMetadataBytes, timer.Token).ConfigureAwait(false);
            using var releases = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timer.Token).ConfigureAwait(false));
            if (releases.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
            Version latest = ProductRelease.ParseTag(ProductRelease.Tag) ?? throw new InvalidDataException();
            UpdateOffer? result = null;
            foreach (var release in releases.RootElement.EnumerateArray())
            {
                timer.Token.ThrowIfCancellationRequested();
                if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("draft", out var draft) ||
                    draft.ValueKind != JsonValueKind.False || Text(release, "tag_name") is not { } tag ||
                    ProductRelease.ParseTag(tag) is not { } version || version <= latest) continue;
                latest = version;
                result = ReadOffer(release, tag);
            }
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException or
                                   JsonException or IOException or InvalidOperationException or FormatException)
        {
            throw new InvalidOperationException("GitHub에서 새 버전을 확인하지 못했습니다. 잠시 후 다시 시도하세요.");
        }
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, bool metadata, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("RandomMultimediaManager");
        request.Headers.Accept.ParseAdd(metadata ? "application/vnd.github+json" : "application/octet-stream");
        if (metadata) request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> OpenAssetAsync(string tag, CancellationToken token)
    {
        var response = await GetAsync(Asset(tag), false, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.OK) return response;
        using (response)
        {
            if (response.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect) ||
                response.Headers.Location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } location ||
                location.UserInfo.Length != 0 || location.Fragment.Length != 0 ||
                location.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException();
            return await GetAsync(location, false, token).ConfigureAwait(false);
        }
    }

    public async Task<string> DownloadAsync(UpdateOffer offer, IProgress<int> percent, CancellationToken cancellationToken)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timer.Token;
        string? staging = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (ProductRelease.ParseTag(ProductRelease.Tag) is not { } current || ProductRelease.ParseTag(offer.Tag) is not { } version || version <= current ||
                offer.ReleasePage.AbsoluteUri != Page(offer.Tag).AbsoluteUri || offer.Bytes is <= 0 or > MaxInstallerBytes ||
                offer.Sha256 is null || !Regex.IsMatch(offer.Sha256, @"\A[0-9a-f]{64}\z")) throw new InvalidDataException();

            using var response = await OpenAssetAsync(offer.Tag, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK ||
                response.Content.Headers.ContentLength is long length && length != offer.Bytes) throw new InvalidDataException();
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var data = new byte[(int)offer.Bytes];
            int total = 0, last = -1;
            while (total < data.Length)
            {
                int read = await stream.ReadAsync(data.AsMemory(total, Math.Min(65536, data.Length - total)), token)
                    .ConfigureAwait(false);
                if (read == 0) throw new InvalidDataException();
                total += read;
                int progress = (int)(total * 99L / data.Length);
                if (progress != last) percent.Report(last = progress);
            }
            if (await stream.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0 ||
                Convert.ToHexStringLower(SHA256.HashData(data)) != offer.Sha256) throw new InvalidDataException();

            token.ThrowIfCancellationRequested();
            RequireRegularDirectory(updates.Parent!);
            updates.Create();
            RequireRegularDirectory(updates);
            var folder = updates.CreateSubdirectory($"{Guid.NewGuid():N}-{offer.Sha256}");
            RequireRegularDirectory(folder);
            string path = Path.Combine(folder.FullName, ProductRelease.Installer);
            string partial = path + ".part";
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 65536, useAsync: true))
            {
                staging = partial;
                await file.WriteAsync(data, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(partial, path);
            staging = path;
            percent.Report(100);
            token.ThrowIfCancellationRequested();
            var previous = Interlocked.Exchange(ref downloaded, new Downloaded(offer, path));
            staging = null;
            if (previous is not null) Remove(previous.Path);
            return path;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException or
                                   UnauthorizedAccessException or IOException or InvalidOperationException or FormatException)
        {
            throw new InvalidOperationException("설치 파일을 받거나 검증하지 못했습니다. 업데이트를 다시 확인하세요.");
        }
        finally
        {
            if (staging is not null) Remove(staging, ownPartial: staging.EndsWith(".part", StringComparison.Ordinal));
        }
    }

    private bool TakeDownload(UpdateOffer offer, string localPath)
    {
        var entry = Volatile.Read(ref downloaded);
        return entry is not null && entry.Offer == offer && entry.Path == localPath &&
            ReferenceEquals(Interlocked.CompareExchange(ref downloaded, null, entry), entry);
    }

    public void DiscardInstaller(UpdateOffer offer, string localPath)
    {
        if (TakeDownload(offer, localPath)) Remove(localPath);
    }

    public void StartInstaller(UpdateOffer offer, string localPath)
    {
        if (!TakeDownload(offer, localPath))
            throw new InvalidOperationException("확인한 설치 파일이 없습니다. 업데이트를 다시 확인하세요.");
        try
        {
            if (!IsOwnFile(localPath, false)) throw new InvalidDataException();
            // Keep the verified image read-locked across Process.Start.
            using var file = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length != offer.Bytes || Convert.ToHexStringLower(SHA256.HashData(file)) != offer.Sha256)
                throw new InvalidDataException();
            start(new ProcessStartInfo(localPath) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(localPath)! });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                   System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Remove(localPath);
            throw new InvalidOperationException("설치 파일을 확인하거나 실행하지 못했습니다. 업데이트를 다시 확인하세요.");
        }
    }

    private void Launch(ProcessStartInfo info)
    {
        var process = Process.Start(info) ?? throw new InvalidOperationException();
        _ = RemoveAfterExitAsync(process, info.FileName);
    }

    private async Task RemoveAfterExitAsync(Process process, string path)
    {
        using (process)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            Remove(path);
        }
    }

    private static void RequireRegularDirectory(DirectoryInfo folder)
    {
        for (DirectoryInfo? current = folder; current is not null; current = current.Parent)
            if ((File.GetAttributes(current.FullName) & FileAttributes.ReparsePoint) != 0) throw new IOException();
    }

    // A setup can outlive the manager. Inspect only our own download directories on the next check.
    private void RemoveLeftovers(CancellationToken token)
    {
        try
        {
            if (!Directory.Exists(updates.FullName)) return;
            RequireRegularDirectory(updates);
            foreach (string folder in Directory.EnumerateDirectories(updates.FullName))
            {
                token.ThrowIfCancellationRequested();
                string path = Path.Combine(folder, ProductRelease.Installer);
                if (path != Volatile.Read(ref downloaded)?.Path) Remove(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private bool IsOwnFile(string path, bool ownPartial)
    {
        var folder = new FileInfo(path).Directory!;
        if (folder.Parent?.FullName != updates.FullName ||
            !Regex.IsMatch(folder.Name, @"\A[0-9a-f]{32}-[0-9a-f]{64}\z") ||
            Path.GetFileName(path) != ProductRelease.Installer + (ownPartial ? ".part" : "")) return false;
        RequireRegularDirectory(folder);
        return Directory.EnumerateFileSystemEntries(folder.FullName).Take(2).SequenceEqual([path]) &&
            (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
    }

    private void Remove(string path, bool ownPartial = false)
    {
        try
        {
            if (!IsOwnFile(path, ownPartial)) return;
            // Windows denies write access to a running image. Keep the handle until deletion.
            using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
            {
                if (!ownPartial && (file.Length is <= 0 or > MaxInstallerBytes ||
                    Convert.ToHexStringLower(SHA256.HashData(file)) != Path.GetDirectoryName(path)![^64..])) return;
                if (!IsOwnFile(path, ownPartial)) return;
                File.Delete(path);
            }
            Directory.Delete(Path.GetDirectoryName(path)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
