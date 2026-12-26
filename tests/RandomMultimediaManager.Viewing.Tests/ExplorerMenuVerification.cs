using System.IO;
using System.Runtime.InteropServices;
using RandomMultimediaManager.Core;
using static RandomMultimediaManager.App.Lifecycle.ExplorerMenu;

internal static class ExplorerMenuVerification
{
    private const string Folder = @"Software\Classes\Directory\shell\RandomMultimediaManager.RandomFolder";
    private const string Background = @"Software\Classes\Directory\Background\shell\RandomMultimediaManager.RandomFolder";

    // No access to the user's registry or Explorer in this suite.
    private sealed class Store : IStore
    {
        public readonly Dictionary<string, Entry> Entries = new();
        public int Writes, Notifications, FailOn;
        public Entry? Read(string key) => Entries.GetValueOrDefault(key);
        public void Write(string key, Entry? value)
        {
            if (value is null) Entries.Remove(key);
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
        var store = new Store();
        string app = Launcher(@"D:\내 앱 & 자료\RandomMultimediaManager.App.exe", "");
        Check(GetState(store, app) == State.NotInstalled && store.Writes == 0, "read only");
        var interrupted = new Store { FailOn = 2 };
        try { Apply(interrupted, app); throw new Exception("Expected failed first installation"); }
        catch (IOException) { }
        Check(GetState(interrupted, app) == State.NotInstalled, "failed first install leaves no verbs");
        Apply(store, app);
        Check(GetState(store, app) == State.Installed && store.Entries.Count == 2, "both verbs");
        foreach (var (key, placeholder) in new[] { (Folder, "%1"), (Background, "%V") })
        {
            var entry = store.Entries[key];
            Check(entry is { Label: "이 폴더에서 랜덤 감상", Selection: "Single" }, "label and selection");
            Check(entry.Command == $"\"D:\\내 앱 & 자료\\RandomMultimediaManager.App.exe\" --random-folder \"{placeholder}\\.\"",
                "quoted command");
            foreach (string path in new[] { @"D:\", @"D:\한글 100% & %V\폴더!", @"\\server\share\" })
            {
                var args = Parse(entry.Command!.Replace(placeholder, path));
                Check(args.Length == 3 && args[1] == "--random-folder"
                    && WindowsPath.Normalize(args[2]) == WindowsPath.Normalize(path), "single path argument");
            }
        }
        Apply(store, app);
        Check(store.Writes == 2 && store.Notifications == 1, "idempotent installation");
        const string host = @"C:\Program Files\dotnet\dotnet.exe";
        string dll = Launcher(host, @"D:\새 폴더\앱.dll");
        Check(dll == "\"C:\\Program Files\\dotnet\\dotnet.exe\" \"D:\\새 폴더\\앱.dll\"", "host with DLL");
        try { Launcher(host, "app.dll"); throw new Exception("Expected invalid DLL path"); }
        catch (InvalidOperationException) { }
        Check(GetState(store, dll) == State.NeedsRepair, "moved executable");
        store.FailOn = store.Writes + 2;
        try { Apply(store, dll); throw new Exception("Expected failed update"); }
        catch (IOException) { }
        Check(GetState(store, app) == State.Installed, "rollback of both verbs");
        Apply(store, dll);
        Check(GetState(store, dll) == State.Installed
            && GetState(store, Launcher(host, @"D:\이동\앱.dll")) == State.NeedsRepair, "moved DLL");
        store.Entries.Remove(Folder);
        Check(GetState(store, dll) == State.NeedsRepair, "partial installation");
        Apply(store, dll);
        Check(GetState(store, dll) == State.Installed, "repair");
        store.FailOn = store.Writes + 2;
        try { Apply(store, null); throw new Exception("Expected failed removal"); }
        catch (IOException) { }
        Check(GetState(store, dll) == State.Installed, "rollback of removal");
        Apply(store, null);
        Check(GetState(store, app) == State.NotInstalled && store.Entries.Count == 0, "remove both verbs");
        store.Entries[Background] = new Entry(null, "other", null, "another.exe");
        int writes = store.Writes;
        Check(GetState(store, app) == State.Conflict, "foreign key");
        foreach (var command in new[] { app, null })
        {
            try { Apply(store, command); throw new Exception("Expected conflict"); }
            catch (InvalidOperationException) { }
        }
        Check(store.Writes == writes && store.Entries[Background].Command == "another.exe", "no conflict writes");
        Console.WriteLine("PASS Explorer menu commands, registration, repair, rollback and conflicts (in memory)");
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
