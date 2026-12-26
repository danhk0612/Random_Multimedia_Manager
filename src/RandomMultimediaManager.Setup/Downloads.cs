using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

namespace RandomMultimediaManager.Setup;

// Only fixed official archives are used. The Windows installation and the user's NuGet cache are not build inputs.
internal sealed class Download
{
    internal const string Sdk = "10.0.401";
    internal static readonly Download Tools = new("dotnet-sdk-" + Sdk + "-win-x64.zip",
        "https://builds.dotnet.microsoft.com/dotnet/Sdk/" + Sdk + "/", 300608304,
        "24b670ad3d923bfcf47df6c3b034152398b42f6dbc388e10d783aee1cfb5e5817d399fc0ae2a12cfa822a55e61d34830ccb15c50ef6efee437ab874bb7c79430");

    internal readonly string Name;
    internal readonly Uri Address;
    internal readonly long Bytes;
    internal string LicensePage => "https://www.nuget.org/packages/" + Address.Segments[2] + Address.Segments[3].TrimEnd('/');
    private readonly string hash;

    private Download(string name, string root, long bytes, string hash)
    {
        Name = name;
        Address = new Uri(root + name);
        Bytes = bytes;
        this.hash = hash;
    }

    internal static Stream Resource(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
        ?? throw new InstallationException("설치 파일이 손상되었습니다. GitHub에서 다시 받으세요.");

    internal static IEnumerable<Download> Packages()
    {
        using var reader = new StreamReader(Resource("Packages.txt"));
        while (reader.ReadLine() is string line)
        {
            var parts = line.Split(' ');
            string id = parts[0], version = parts[1];
            yield return new Download($"{id}.{version}.nupkg",
                $"https://api.nuget.org/v3-flatcontainer/{id}/{version}/",
                long.Parse(parts[2], CultureInfo.InvariantCulture), parts[3]);
        }
    }

    internal static string Digest(Stream stream, bool sha512 = false)
    {
        using HashAlgorithm algorithm = sha512 ? SHA512.Create() : SHA256.Create();
        return BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    internal bool Matches(string path)
    {
        using var input = File.OpenRead(path);
        return input.Length == Bytes && Digest(input, hash.Length == 128) == hash;
    }

    private void Fetch(string path, Action<long> progress, CancellationToken token)
    {
        var request = (HttpWebRequest)WebRequest.Create(Address);
        request.AllowAutoRedirect = false;
        request.UserAgent = "RandomMultimediaManager-Setup";
        request.Timeout = request.ReadWriteTimeout = 60000;
        using var registration = token.Register(request.Abort);
        using var response = (HttpWebResponse)request.GetResponse();
        if (response.StatusCode != HttpStatusCode.OK ||
            (response.ContentLength >= 0 && response.ContentLength != Bytes)) throw new InvalidDataException();
        using var input = response.GetResponseStream();
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        long total = 0;
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            total += read;
            if (total > Bytes) throw new InvalidDataException();
            output.Write(buffer, 0, read);
            progress(total);
        }
        if (total != Bytes) throw new InvalidDataException();
    }

    internal static void Collect(string folder, string cache, bool keep, Action<int, string> progress, CancellationToken token)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;
        Directory.CreateDirectory(folder);
        var inputs = new[] { Tools }.Concat(Packages()).ToArray();
        long total = inputs.Sum(item => item.Bytes), done = 0;
        int last = -1;
        foreach (var item in inputs)
        {
            token.ThrowIfCancellationRequested();
            string target = Path.Combine(folder, item.Name);
            string cached = Path.Combine(cache, item.Name);
            progress((int)(done * 65 / total), "설치 파일 확인 중  ·  " + item.Name);
            bool reuse = File.Exists(cached) && item.Matches(cached);
            if (reuse)
                File.Copy(cached, target);
            else
            {
                try
                {
                    item.Fetch(target, n =>
                    {
                        int percent = (int)((done + n) * 65 / total);
                        if (last == percent) return;
                        last = percent;
                        progress(percent, $"공식 배포처에서 받는 중  ·  {(done + n) / 1000000} / {total / 1000000} MB");
                    }, token);
                }
                catch (Exception ex) when (ex is WebException or InvalidDataException or IOException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new InstallationException($"{item.Address.Host}에서 {item.Name} 파일을 받지 못했습니다. 인터넷 연결과 디스크 여유 공간을 확인한 뒤 다시 시도하세요.", ex);
                }
            }
            if (!item.Matches(target))
                throw new InstallationException(item.Name + " 파일이 배포 정보와 일치하지 않아 설치를 중단했습니다. 다시 시도하세요.");
            if (keep && !reuse)
            {
                Directory.CreateDirectory(cache);
                if (File.Exists(cached))
                {
                    // Replace a corrupt archive only after a verified recovery download.
                    string part = Path.Combine(folder, "update-cache.tmp");
                    File.Copy(target, part);
                    File.Replace(part, cached, null);
                }
                else File.Copy(target, cached);
            }
            done += item.Bytes;
        }
    }
}
