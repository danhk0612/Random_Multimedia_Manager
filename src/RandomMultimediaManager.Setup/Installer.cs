using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using RandomMultimediaManager.App.Updates;

namespace RandomMultimediaManager.Setup;

internal class InstallationException : Exception
{
    internal InstallationException(string message, Exception inner = null) : base(message, inner) { }
}

internal sealed class InstallBusyException : InstallationException
{
    internal InstallBusyException(Exception inner) : base("관리 창의 ‘종료’로 감상과 트레이까지 완전히 종료한 뒤 다시 시도하세요.", inner) { }
}

internal sealed partial class Installer
{
    private const string Marker = "RMM-install.txt";
    internal const string Manager = "RandomMultimediaManager.App.exe";
    private static readonly string[] Required =
    {
        Manager, "RandomMultimediaManager.Player.exe", "RandomMultimediaManager.App.dll",
        "RandomMultimediaManager.Player.dll", "RandomMultimediaManager.Core.dll", "coreclr.dll",
        "hostfxr.dll", "e_sqlite3.dll", "libSkiaSharp.dll", @"libvlc\win-x64\libvlc.dll",
        @"libvlc\win-x64\libvlccore.dll", @"libvlc\win-x64\plugins\codec\libavcodec_plugin.dll"
    };

    private readonly string channel;
    private readonly string programs;
    private readonly string desktop;
    private readonly string setupRoot;
    private string prepared;
    internal string InstallPath { get; }
    internal string Tag => ProductRelease.Tag;
    internal bool IsInstalled => File.Exists(Path.Combine(InstallPath, Marker));
    internal string Cache => Path.Combine(setupRoot, "Cache");
    internal bool Cached => File.Exists(Path.Combine(Cache, Download.Tools.Name));

    internal Installer(string local, string channel, string programs = null, string desktop = null)
    {
        if (string.IsNullOrWhiteSpace(local) || !Path.IsPathRooted(local))
            throw new InstallationException("로컬 앱 데이터 폴더를 찾지 못했습니다.");
        InstallPath = Path.Combine(local, "Programs", "RandomMultimediaManager");
        setupRoot = Path.Combine(local, "RandomMultimediaManager-Setup");
        this.channel = channel;
        this.programs = programs;
        this.desktop = desktop;
    }

    internal IDisposable Prepare(bool keepCache, Action<int, string> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckDestination();
        if (new DriveInfo(Path.GetPathRoot(InstallPath)).AvailableFreeSpace < 5_000_000_000)
            throw new InstallationException("설치할 드라이브에 여유 공간을 5GB 이상 확보한 뒤 다시 시도하세요.");
        var work = new Workspace(this);
        try
        {
            Download.Collect(Path.Combine(work.Path, "feed"), Cache, keepCache, progress, cancellationToken);
            prepared = LocalBuild.Publish(work.Path, progress, cancellationToken);
            progress(96, "관리·재생 프로그램 파일 확인 중");
            Validate(prepared);
            File.WriteAllLines(Path.Combine(prepared, Marker), new[] { Tag, Fingerprint(prepared) });
            cancellationToken.ThrowIfCancellationRequested();
            return work;
        }
        catch
        {
            work.Dispose();
            throw;
        }
    }

    private static bool Link(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void Validate(string folder)
    {
        foreach (string name in Required)
        {
            var file = new FileInfo(Path.Combine(folder, name));
            if (!file.Exists || file.Length == 0)
                throw new InstallationException("설치에 필요한 파일이 없습니다. 설치 파일을 다시 받아 주세요. (" + name + ")");
        }
    }

    private void CheckDestination()
    {
        if (!Directory.Exists(InstallPath) && !File.Exists(InstallPath)) return;
        string marker = Path.Combine(InstallPath, Marker);
        if (Link(InstallPath) || !File.Exists(marker) || Link(marker) || new FileInfo(marker).Length > 256)
            throw new InstallationException("설치할 위치에 출처를 확인할 수 없는 폴더나 파일이 있습니다. 내용을 보존하고 다른 위치로 옮긴 뒤 시도하세요.");
        var current = ProductRelease.ParseTag(File.ReadLines(marker).FirstOrDefault());
        if (current is null || current > ProductRelease.ParseTag(Tag))
            throw new InstallationException("설치된 버전을 확인할 수 없거나 더 최신입니다. 최신 설치 파일을 사용하세요.");
    }

    // A new client cannot start a session while binaries change. Never force-close a running viewer.
    private NamedPipeServerStream Reserve()
    {
        try { return new NamedPipeServerStream(channel, PipeDirection.InOut, 1); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new InstallBusyException(ex);
        }
    }

    internal string Commit()
    {
        if (prepared is null) throw new InvalidOperationException();
        using var reservation = Reserve();
        CheckDestination();
        Validate(prepared);
        if (!Unchanged(prepared) || File.ReadLines(Path.Combine(prepared, Marker)).First() != Tag)
            throw new InstallationException("준비한 파일이 변경되어 설치를 중단했습니다. 설치를 다시 시작하세요.");
        Directory.CreateDirectory(Path.GetDirectoryName(InstallPath));
        string backup = InstallPath + ".previous";
        if (Directory.Exists(backup) || File.Exists(backup)) backup += "-" + Guid.NewGuid().ToString("N");
        MoveIntoPlace(prepared, backup);
        prepared = null;
        string warning = AddStartMenu();
        if (Directory.Exists(backup) && (!Unchanged(backup) || !TryClean(backup)))
            return warning + "추가되거나 변경된 파일이 있어 이전 폴더를 남겨 두었습니다.\r\n" + backup;
        return warning;
    }

    internal void MoveIntoPlace(string source, string backup)
    {
        bool replacing = Directory.Exists(InstallPath);
        if (replacing)
        {
            try { Directory.Move(InstallPath, backup); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InstallBusyException(ex);
            }
        }
        try { Directory.Move(source, InstallPath); }
        catch
        {
            if (replacing)
            {
                try { Directory.Move(backup, InstallPath); }
                catch (Exception ex)
                {
                    throw new InstallationException("이전 설치를 복원하지 못했습니다. 기존 파일은 이곳에 있습니다.\r\n" + backup, ex);
                }
            }
            throw;
        }
    }

    // Only a byte-for-byte copy of an installation we created may be retired.
    private static string Fingerprint(string root)
    {
        var list = new StringBuilder();
        void Visit(string path)
        {
            if (Link(path)) throw new IOException();
            foreach (string file in Directory.EnumerateFileSystemEntries(path).OrderBy(x => x, StringComparer.Ordinal))
            {
                if (Link(file)) throw new IOException();
                if (file == Path.Combine(root, Marker)) continue;
                list.Append(file.Substring(root.Length)).Append('\n');
                if (Directory.Exists(file)) Visit(file);
                else
                {
                    using var stream = File.OpenRead(file);
                    list.Append(Download.Digest(stream)).Append('\n');
                }
            }
        }
        Visit(root);
        using var data = new MemoryStream(Encoding.UTF8.GetBytes(list.ToString()));
        return Download.Digest(data);
    }

    private static bool Unchanged(string folder)
    {
        try
        {
            string marker = Path.Combine(folder, Marker);
            if (Link(marker) || new FileInfo(marker).Length > 256) return false;
            string[] lines = File.ReadAllLines(marker);
            return lines.Length == 2 && ProductRelease.ParseTag(lines[0]) != null && lines[1] == Fingerprint(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool TryClean(string path)
    {
        try
        {
            if (Link(path)) return false;
            Directory.Delete(path, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private sealed class Workspace : IDisposable
    {
        private readonly Installer owner;
        internal string Path { get; }

        internal Workspace(Installer owner)
        {
            this.owner = owner;
            Path = Directory.CreateDirectory(System.IO.Path.Combine(owner.setupRoot, Guid.NewGuid().ToString("N"))).FullName;
        }

        private bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            owner.prepared = null;
            for (int i = 0; i < 5; ++i)
            {
                if (!Directory.Exists(Path) || TryClean(Path)) return;
                Thread.Sleep(300);
            }
            throw new InstallationException("일부 임시 파일을 정리하지 못했습니다. 설치 프로그램을 종료한 후 확인하세요.\r\n" + Path);
        }
    }
}
