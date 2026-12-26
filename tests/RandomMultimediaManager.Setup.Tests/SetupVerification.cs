using System;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using RandomMultimediaManager.App.Updates;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace RandomMultimediaManager.Setup;

// The runner references the actual installer EXE. All paths (including shortcuts) are test-only.
internal static class SetupVerification
{
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }

    private static void Expect<T>(Action action, string name) where T : Exception
    {
        try { action(); }
        catch (T) { Console.WriteLine("PASS " + name); return; }
        throw new InvalidOperationException(name);
    }

    private static void Progress(int value, string text)
    {
        if (value % 10 == 0 || value > 65) Console.WriteLine($"{value}% {text}");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Verify(args);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Verify(string[] args)
    {
        string root = Path.GetFullPath(args[0]);
        if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Expected a new test folder.");
        Directory.CreateDirectory(root);
        string local = Path.Combine(root, "새 사용자 01");
        string menu = Path.Combine(root, "TestMenu"), desktop = Path.Combine(root, "TestDesktop");
        string channel = "RMM-setup-test-" + Guid.NewGuid().ToString("N");
        var setup = new Installer(local, channel, menu, desktop);
        Check(!setup.IsInstalled && !setup.Cached, "empty local folder");
        var assembly = typeof(Installer).Assembly;
        Check(assembly.GetManifestResourceNames().OrderBy(x => x, StringComparer.Ordinal)
            .SequenceEqual(new[] { "Commit.txt", "LICENSE", "Packages.txt", "Source.zip" }), "only intended embedded resources");
        using (var zip = new ZipArchive(Download.Resource("Source.zip")))
        {
            string[] allowed = { "LICENSE", "NuGet.Config", "global.json", "packaging/USER_GUIDE.md" };
            string[] extensions = { ".cs", ".csproj", ".sql", ".xaml" };
            Check(zip.Entries.All(e => allowed.Contains(e.FullName) ||
                (new[] { "App", "Core", "Player" }.Any(p => e.FullName.StartsWith("src/RandomMultimediaManager." + p + "/", StringComparison.Ordinal))
                && (extensions.Contains(Path.GetExtension(e.Name)) || e.Name == "packages.lock.json"))),
                "text inputs only, no bundled runtime or plug-ins");
            Check(zip.Entries.Count(e => e.Name == "packages.lock.json") == 3 && zip.GetEntry("global.json") != null,
                "three lock files and pinned SDK");
        }
        var packages = Download.Packages().ToArray();
        Check(packages.Length == 15 && packages.Sum(d => d.Bytes) + Download.Tools.Bytes == 647014764 &&
            packages.All(d => d.Address.Scheme == "https" && d.Address.Host == "api.nuget.org") &&
            Download.Tools.Address.Host == "builds.dotnet.microsoft.com", "exact download set and origins");
        Expect<OperationCanceledException>(() => setup.Prepare(false, Progress, new CancellationToken(true)), "cancel before network");
        var foreign = new Installer(Path.Combine(root, "other"), channel);
        Directory.CreateDirectory(foreign.InstallPath);
        string note = Path.Combine(foreign.InstallPath, "keep.txt");
        File.WriteAllText(note, "unrelated");
        Expect<InstallationException>(() => foreign.Prepare(false, Progress, default), "preserve unmarked folder");
        Check(File.ReadAllText(note) == "unrelated", "unmarked content unchanged");
        File.WriteAllText(Path.Combine(foreign.InstallPath, "RMM-install.txt"), "v99.0.1");
        Expect<InstallationException>(() => foreign.Prepare(false, Progress, default), "refuse downgrade before network");
        Check(!Download.Tools.Matches(note), "reject wrong archive length");
        if (args.Length < 2) return;
        if (args[1] != "--online")
        {
            Directory.CreateDirectory(setup.Cache);
            foreach (var item in packages.Append(Download.Tools))
            {
                string input = Path.Combine(args[1], item.Name);
                if (!item.Matches(input)) throw new IOException("Invalid input " + item.Name);
                File.Copy(input, Path.Combine(setup.Cache, item.Name));
            }
        }
        string data = Directory.CreateDirectory(Path.Combine(local, "RandomMultimediaManager")).FullName;
        string db = Path.Combine(data, "library.db");
        string consent = Path.Combine(data, "updates-on-start.txt");
        File.WriteAllText(db, "simulated library");
        File.WriteAllText(consent, "true");
        using (setup.Prepare(true, Progress, default))
        {
            using (var busy = new NamedPipeServerStream(channel, PipeDirection.InOut, 1))
            {
                Expect<InstallBusyException>(() => setup.Commit(), "running application blocks commit");
                Check(!Directory.Exists(setup.InstallPath), "no partial installation");
            }
            Check(setup.Commit() == "", "first install after same-stage retry");
        }
        string manager = Path.Combine(setup.InstallPath, Installer.Manager);
        Check(File.Exists(manager) && File.Exists(Path.Combine(setup.InstallPath, "RandomMultimediaManager.Player.exe")),
            "both launchers installed");
        Check(System.Diagnostics.FileVersionInfo.GetVersionInfo(manager).ProductVersion.StartsWith(ProductRelease.Tag, StringComparison.Ordinal),
            "manager file metadata identifies the release");
        string rollback = setup.InstallPath + ".rollback";
        Expect<IOException>(() => setup.MoveIntoPlace(Path.Combine(local, "missing"), rollback),
            "failed replacement raises an error");
        Check(File.Exists(manager) && !Directory.Exists(rollback), "restore old installation after failed rename");
        Check(Directory.GetFiles(menu, "*.lnk").Length == 2, "two per-user start links in isolated folder");
        setup.CreateShortcut();
        setup.CreateShortcut();
        Check(Directory.GetFiles(desktop, "*.lnk").Length == 1, "desktop link is optional and repeatable");
        Check(setup.IsInstalled && setup.Cached && Directory.GetFiles(setup.Cache).Length == 16,
            "verified cache for next install");
        Check(Directory.GetDirectories(Path.GetDirectoryName(setup.Cache)).Length == 1, "first build scratch removed");

        Check(File.ReadLines(Path.Combine(setup.InstallPath, "RMM-components.txt")).Count() == 17 &&
            File.Exists(Path.Combine(setup.InstallPath, "DOTNET-LICENSE.txt")), "component notices available after setup");
        string marker = Path.Combine(setup.InstallPath, "RMM-install.txt");
        var version = File.ReadAllLines(marker);
        Check(version[0] == ProductRelease.Tag, "installed version equals application version");
        version[0] = "v0.1.0-preview.2";
        File.WriteAllLines(marker, version);
        string extra = Path.Combine(setup.InstallPath, "keep-test.txt");
        File.WriteAllText(extra, "unrelated");
        using (var cancel = new CancellationTokenSource())
        {
            Expect<OperationCanceledException>(() =>
                setup.Prepare(false, (n, _) => { if (n >= 66) cancel.Cancel(); }, cancel.Token),
                "cancel after package verification");
        }
        Check(File.Exists(manager) && File.ReadLines(marker).First() == version[0], "cancel leaves installed version intact");
        var small = packages.OrderBy(file => file.Bytes).First();
        string cached = Path.Combine(setup.Cache, small.Name);
        if (args[1] == "--online")
        {
            using (var corrupt = File.Open(cached, FileMode.Open, FileAccess.Write)) corrupt.WriteByte(0);
            Check(!small.Matches(cached), "reject corrupt cache of matching length");
        }
        using (setup.Prepare(true, Progress, default))
        {
            Check(small.Matches(cached), "cache verified before reuse or repaired after download");
            Check(setup.Commit().Contains(".previous"), "preserve modified previous installation");
        }
        Check(File.ReadAllText(Path.Combine(setup.InstallPath + ".previous", "keep-test.txt")) == "unrelated" &&
            File.ReadLines(marker).First() == ProductRelease.Tag, "upgrade and retain added file");
        Check(File.ReadAllText(db) == "simulated library" && File.ReadAllText(consent) == "true", "unmodified data and settings");
        Check(Directory.GetDirectories(Path.GetDirectoryName(setup.Cache)).Length == 1, "upgrade scratch removed");
        using (var cancel = new CancellationTokenSource())
        {
            Expect<OperationCanceledException>(() =>
                setup.Prepare(false, (n, _) => { if (n == 86) cancel.CancelAfter(500); }, cancel.Token),
                "cancel while publishing with private SDK");
        }
        Check(File.Exists(manager) && Directory.GetDirectories(Path.GetDirectoryName(setup.Cache)).Length == 1,
            "clean up interrupted SDK without changing installation");
        Console.WriteLine("PASS installed product ready for isolated checks");
    }
}
