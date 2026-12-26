using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using RandomMultimediaManager.App.Scanning;
using RandomMultimediaManager.Core;
using static RandomMultimediaManager.App.Lifecycle.ExplorerMenu;

internal static class ExplorerMenuVerification
{
    private const string Folder = @"Software\Classes\Directory\shell\RandomMultimediaManager.RandomFolder";
    private const string Background = @"Software\Classes\Directory\Background\shell\RandomMultimediaManager.RandomFolder";
    private const string Shared = @"Software\Classes\RandomMultimediaManager.FileActions";
    private const string Shell = Shared + @"\shell";

    // No access to the user's registry or Explorer in this suite.
    private sealed class Store : IStore
    {
        public readonly Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);
        public int Writes, Notifications, FailOn;
        public Entry? Read(string key) => Entries.GetValueOrDefault(key);
        public void Write(string key, Entry? value)
        {
            if (value is null)
            {
                Check(!Entries.Keys.Any(child => child.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)),
                    "owned parent removed before children");
                Entries.Remove(key);
            }
            else Entries[key] = value;
            if (++Writes == FailOn) throw new IOException("Simulated partial write.");
        }
        public void Notify() => Notifications++;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Explorer menu: " + message);
    }

    public static void Run()
    {
        const string directory = @"D:\내 앱 & 자료 100% %1 %V!";
        const string app = directory + @"\RandomMultimediaManager.App.exe";
        const string player = directory + @"\RandomMultimediaManager.Player.exe";
        var launch = ResolveLaunchers(app, "", path => path == player);
        Check(launch == ResolveLaunchers(player, "", path => path == app), "same menu from either EXE");
        Check(launch.Manager == "\"" + app.Replace("%", "%%") + "\"" &&
            launch.Player == "\"" + player.Replace("%", "%%") + "\"", "literal executable paths");
        var single = ResolveLaunchers(app, "", _ => false);
        Check(single.Manager == single.Player && single.Manager == launch.Manager, "App-only build");

        const string host = @"C:\Program Files\dotnet\dotnet.exe";
        const string appDll = @"D:\새 폴더\RandomMultimediaManager.App.dll";
        const string playerDll = @"D:\새 폴더\RandomMultimediaManager.Player.dll";
        var dll = ResolveLaunchers(host, appDll, path => path == playerDll);
        Check(dll.Manager == $"\"{host}\" \"{appDll}\"" && dll.Player == $"\"{host}\" \"{playerDll}\"" &&
            ResolveLaunchers(host, appDll, _ => false).Player == dll.Manager, "host with one or two DLLs");
        try { Launcher(host, "app.dll"); throw new Exception("Expected invalid DLL path"); }
        catch (InvalidOperationException) { }

        var store = new Store();
        Check(GetState(store, launch) == State.NotInstalled && store.Writes == 0, "read only");
        int count = 4 + 2 + 7 + LibraryScanner.TargetExtensions.Count;
        CheckRollback(store, launch, count);
        const string legacy = "RandomMultimediaManager/RandomFolder/1";
        store.Entries[Folder] = new(legacy, "이 폴더에서 랜덤 감상", "Single", $"{single.Manager} --random-folder \"%1\\.\"");
        store.Entries[Background] = new(legacy, "이 폴더에서 랜덤 감상", "Single", $"{single.Manager} --random-folder \"%V\\.\"");
        Check(GetState(store, launch) == State.NeedsRepair, "existing two-verb menu can be upgraded");
        VerifyPrivateHive(launch, dll, store);
        CheckRollback(store, launch, count);
        Apply(store, launch);
        Check(GetState(store, launch) == State.Installed && store.Entries.Count == count, "upgraded and complete");
        foreach (var (key, placeholder) in new[] { (Folder, "%1"), (Background, "%V") })
        {
            var random = store.Entries[key];
            var add = store.Entries[key.Replace(".RandomFolder", ".AddFolder")];
            Check(random is { Label: "이 폴더에서 랜덤 감상", Selection: "Single", Marker: legacy } &&
                add is { Label: "이 폴더 추가", Selection: "Single" }, "folder commands");
            foreach (string path in new[] { @"D:\", @"D:\한글 100% & %V\폴더!", @"\\server\share\" })
            {
                VerifyCommand(random.Command!, placeholder, player, "--random-folder", path, folder: true);
                VerifyCommand(add.Command!, placeholder, app, "--add-folder", path, folder: true);
            }
        }

        foreach (string extension in LibraryScanner.TargetExtensions)
            Check(store.Entries[FileMenu(extension)] is { Label: null, Command: null, Selection: "Single",
                MuiVerb: "Random Multimedia Manager", ExtendedSubCommandsKey: "RandomMultimediaManager.FileActions" },
                "shared file menu " + extension);
        string[] options = ["--open-file", "--random-file-folder", "--manage-file", "--add-file-folder",
            "--favorite-file", "--exclude-for-period", "--exclude-file"];
        var actions = store.Entries.Where(p => p.Key.StartsWith(Shell + "\\", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToArray();
        Check(actions.Length == options.Length, "only the seven shared file actions");
        for (int i = 0; i < actions.Length; i++)
        {
            Check(actions[i] is { Selection: "Single", MuiVerb.Length: > 0, Label: null }, options[i]);
            VerifyCommand(actions[i].Command!, "%1", i < 2 ? player : app, options[i],
                @"D:\자막 %V & %1\연습 (2) ^ 대화! 100%.mkv", folder: false);
        }

        int writes = store.Writes, notifications = store.Notifications;
        Apply(store, launch);
        Check(store.Writes == writes && store.Notifications == notifications, "idempotent installation");
        Check(GetState(store, dll) == State.NeedsRepair, "moved executable");
        CheckRollback(store, dll, 11);
        Apply(store, dll);
        Check(GetState(store, dll) == State.Installed && GetState(store,
            ResolveLaunchers(host, @"D:\이동\앱.dll", _ => false)) == State.NeedsRepair, "moved DLL");
        store.Entries.Remove(FileMenu(".mp4"));
        Check(GetState(store, dll) == State.NeedsRepair, "partial installation");
        Apply(store, dll);
        Check(GetState(store, dll) == State.Installed, "repair");
        CheckRollback(store, null, count);
        Apply(store, null);
        Check(GetState(store, launch) == State.NotInstalled && store.Entries.Count == 0, "remove all owned keys");

        foreach (string key in new[] { Background, FileMenu(".cbz"), Shared, Shell, Shell + @"\03Manage" })
        {
            var foreign = new Store();
            Apply(foreign, single);
            foreign.Entries[key] = new(null, "other", null, "another.exe");
            int before = foreign.Writes;
            Check(GetState(foreign, launch) == State.Conflict, "unmarked key " + key);
            foreach (var command in new[] { launch, null })
            {
                try { Apply(foreign, command); throw new Exception("Expected conflict"); }
                catch (InvalidOperationException) { }
            }
            Check(foreign.Writes == before && foreign.Entries[key].Command == "another.exe", "no conflict writes");
        }
        Console.WriteLine("PASS Explorer folders, shared file menu, launchers, upgrade, repair, rollback and conflicts (in memory)");
    }

    private static void VerifyPrivateHive(Launchers launch, Launchers moved, Store legacy)
    {
        // RegLoadAppKey creates a private file. Never map a test key into the user's shell.
        var directory = Directory.CreateTempSubdirectory("rmm-explorer-");
        try
        {
            int status = RegLoadAppKeyW(Path.Combine(directory.FullName, "test.dat"), out var handle,
                0x2001f, 1, 0); // KEY_READ | KEY_WRITE, REG_PROCESS_APPKEY
            if (status != 0) throw new System.ComponentModel.Win32Exception(status);
            using var hive = RegistryKey.FromHandle(handle);
            int notifications = 0;
            var registry = new UserRegistry(hive, () => notifications++);
            Check(GetState(registry, launch) == State.NotInstalled, "new private registry");
            const string other = @"Software\Classes\Directory\shell\AnotherApp";
            using (var neighbor = hive.CreateSubKey(other)) neighbor.SetValue("", "keep");
            foreach (var (path, value) in legacy.Entries) registry.Write(path, value);
            Check(GetState(registry, launch) == State.NeedsRepair, "native legacy registry");
            Apply(registry, launch);
            Apply(registry, launch);
            Check(GetState(registry, launch) == State.Installed && notifications == 1, "native registration");
            using (var verbs = hive.OpenSubKey(Shell))
                Check(verbs?.SubKeyCount == 7, "native file verbs");
            foreach (string extension in LibraryScanner.TargetExtensions)
            {
                using var menu = hive.OpenSubKey(FileMenu(extension));
                Check(menu?.GetValue("ExtendedSubCommandsKey") as string == "RandomMultimediaManager.FileActions"
                    && menu.GetValue("") is null, "native submenu " + extension);
            }
            Apply(registry, moved);
            Check(GetState(registry, moved) == State.Installed && GetState(registry, launch) == State.NeedsRepair
                && notifications == 2, "native move");
            using (var verb = hive.OpenSubKey(Shell + @"\03Manage", writable: true)!)
            {
                verb.SetValue("OtherApp", 1);
                Check(GetState(registry, moved) == State.Conflict, "native foreign value");
                try { Apply(registry, null); throw new Exception("Expected conflict"); }
                catch (InvalidOperationException) { }
                Check(verb.GetValue("OtherApp") is 1 && notifications == 2, "native foreign value preserved");
                verb.DeleteValue("OtherApp");
            }
            Check(GetState(registry, moved) == State.Installed, "native conflict had no partial removal");
            Apply(registry, null);
            using var untouched = hive.OpenSubKey(other);
            Check(GetState(registry, moved) == State.NotInstalled && notifications == 3
                && untouched?.GetValue("") as string == "keep", "native removal preserves neighbor");
        }
        finally { directory.Delete(recursive: true); }
        Console.WriteLine("PASS Explorer upgrade, move, conflict and removal in a private registry hive");
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegLoadAppKeyW(string file, out SafeRegistryHandle handle,
        uint access, uint options, uint reserved);

    private static string FileMenu(string extension) =>
        @"Software\Classes\SystemFileAssociations\" + extension + @"\shell\RandomMultimediaManager";

    private static void CheckRollback(Store store, Launchers? launch, int steps)
    {
        var before = store.Entries.ToArray();
        for (int step = 1; step <= steps; step++)
        {
            store.FailOn = store.Writes + step;
            try { Apply(store, launch); throw new Exception("Expected partial write"); }
            catch (IOException) { }
            Check(store.Entries.Count == before.Length && before.All(pair => store.Read(pair.Key) == pair.Value),
                $"exact rollback on write {step}");
        }
    }

    private static void VerifyCommand(string template, string placeholder, string executable, string option, string path, bool folder)
    {
        string argument = folder ? $"\"{placeholder}\\.\"" : $"\"{placeholder}\"";
        Check(template.EndsWith(argument, StringComparison.Ordinal), "quoted argument " + option);
        string command = template[..^argument.Length].Replace("%%", "%") + argument.Replace(placeholder, path);
        var args = Parse(command);
        Check(args.Length == 3 && args[0] == executable && args[1] == option &&
            (folder ? WindowsPath.Normalize(args[2]) == WindowsPath.Normalize(path) : args[2] == path),
            "single path argument " + option);
    }

    private static string[] Parse(string command)
    {
        nint argv = CommandLineToArgvW(command, out int count);
        if (argv == 0) throw new InvalidOperationException("CommandLineToArgvW failed");
        try
        {
            return Enumerable.Range(0, count)
                .Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!).ToArray();
        }
        finally { LocalFree(argv); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint buffer);
}
