using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using RandomMultimediaManager.App.Updates;

namespace RandomMultimediaManager.Setup;

internal static class LocalBuild
{
    private const string Project = @"src\RandomMultimediaManager.Player\RandomMultimediaManager.Player.csproj";

    internal static string Publish(string work, Action<int, string> progress, CancellationToken token)
    {
        string source = Path.Combine(work, "source"), sdk = Path.Combine(work, "sdk");
        string feed = Path.Combine(work, "feed"), output = Path.Combine(work, "app");
        progress(66, "설치 도구 압축 푸는 중");
        using (var tools = File.OpenRead(Path.Combine(feed, Download.Tools.Name)))
            Extract(tools, sdk, token);
        using (var archive = Download.Resource("Source.zip"))
            Extract(archive, source, token);

        using var reader = new StreamReader(Download.Resource("Commit.txt"));
        var commit = reader.ReadToEnd().Trim();
        if (!Regex.IsMatch(commit, @"\A[0-9a-f]{40}\z")) throw new InvalidDataException();
        string common = " " + Project + " -r win-x64 -p:RuntimeFrameworkVersion=10.0.12" +
            " --disable-build-servers -m:1 -p:UseSharedCompilation=false" +
            " -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false" +
            " -p:ImportDirectoryPackagesProps=false -p:ImportUserLocationsByWildcardBeforeMicrosoftCommonProps=false" +
            " -p:ImportUserLocationsByWildcardAfterMicrosoftCommonTargets=false";
        progress(76, "필요한 구성 요소 연결 중");
        Run(work, "restore" + common + @" -p:SelfContained=true --locked-mode --source ..\feed" +
            @" --packages ..\packages --configfile NuGet.Config", "구성 요소 연결", token);
        progress(86, "관리 프로그램과 재생 프로그램 만드는 중");
        Run(work, "publish" + common + @" -c Release --no-restore --self-contained true -o ..\app" +
            " -p:PublishSingleFile=false -p:PublishTrimmed=false -p:PublishReadyToRun=false" +
            " -p:ContinuousIntegrationBuild=true -p:SourceRevisionId=" + commit +
            " -p:InformationalVersion=" + ProductRelease.Tag +
            " \"-p:PathMap=" + source + "=/_\"", "프로그램 준비", token);
        token.ThrowIfCancellationRequested();
        File.Copy(Path.Combine(source, "LICENSE"), Path.Combine(output, "RMM-LICENSE.txt"));
        File.Copy(Path.Combine(source, "packaging", "USER_GUIDE.md"), Path.Combine(output, "USER_GUIDE.md"));
        File.WriteAllText(Path.Combine(output, "RMM-commit.txt"), commit);
        File.Copy(Path.Combine(sdk, "LICENSE.txt"), Path.Combine(output, "DOTNET-LICENSE.txt"));
        using (var notices = new StreamWriter(Path.Combine(output, "RMM-components.txt")))
        {
            notices.WriteLine("Microsoft .NET SDK " + Download.Sdk + " (설치 도구) · DOTNET-LICENSE.txt");
            notices.WriteLine("https://dotnet.microsoft.com/en-us/dotnet_library_license.htm");
            foreach (var item in Download.Packages()) notices.WriteLine(item.LicensePage);
        }
        return output;
    }

    private static void Extract(Stream stream, string directory, CancellationToken token)
    {
        string root = Directory.CreateDirectory(directory).FullName + Path.DirectorySeparatorChar;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            if (entry.Name.Length == 0) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            entry.ExtractToFile(path);
        }
    }

    private static void Run(string work, string arguments, string step, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sdk = Path.Combine(work, "sdk");
        var info = new ProcessStartInfo(Path.Combine(sdk, "dotnet.exe"), arguments)
        {
            WorkingDirectory = Path.Combine(work, "source"),
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        // A developer's local SDK, fallback packages or MSBuild extensions must not affect installation.
        var env = info.EnvironmentVariables;
        foreach (var key in env.Keys.Cast<string>().Where(key =>
            Regex.IsMatch(key, "^(DOTNET_|MSBUILD|NUGET_|COREHOST_)", RegexOptions.IgnoreCase)).ToArray())
            env.Remove(key);
        env["DOTNET_ROOT"] = env["DOTNET_ROOT_X64"] = sdk;
        env["DOTNET_CLI_HOME"] = Directory.CreateDirectory(Path.Combine(work, "home")).FullName;
        env["TEMP"] = env["TMP"] = Directory.CreateDirectory(Path.Combine(work, "temp")).FullName;
        env["PATH"] = sdk + ";" + Environment.SystemDirectory;
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        env["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true";
        env["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        env["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        env["MSBUILDDISABLENODEREUSE"] = "1";
        env["NUGET_PACKAGES"] = Path.Combine(work, "packages");
        var errors = new ConcurrentQueue<string>();
        void Capture(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is null || !errors.IsEmpty) return;
            var match = Regex.Match(e.Data, @"\berror ([A-Z]{2,10}\d+)\b");
            if (match.Success) errors.Enqueue(match.Groups[1].Value);
        }
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += Capture;
        process.ErrorDataReceived += Capture;
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var watch = Stopwatch.StartNew();
        while (!process.WaitForExit(250))
        {
            if (!token.IsCancellationRequested && watch.Elapsed < TimeSpan.FromMinutes(15)) continue;
            // Only the SDK instance started for this private build may be stopped.
            try { process.Kill(); }
            catch (InvalidOperationException) when (process.HasExited) { }
            process.WaitForExit();
            token.ThrowIfCancellationRequested();
            throw new InstallationException(step + " 시간이 초과되었습니다. 잠시 후 다시 시도하세요.");
        }
        process.WaitForExit();
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            string code = errors.TryPeek(out var error) ? error : process.ExitCode.ToString();
            throw new InstallationException($"{step} 단계에서 오류가 발생했습니다 ({code}). 디스크 공간과 폴더 쓰기 권한을 확인하고 다시 시도하세요.");
        }
    }
}
