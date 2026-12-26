using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using RandomMultimediaManager.App.Scanning;

namespace RandomMultimediaManager.App.Lifecycle;

internal static class ExplorerMenu
{
    internal enum State { NotInstalled, Installed, NeedsRepair, Conflict }

    private const string Classes = @"Software\Classes\";
    private const string FileMenu = "RandomMultimediaManager.FileActions";
    private const string Shared = Classes + FileMenu;
    private const string Shell = Shared + @"\shell";
    private const string Associations = Classes + @"SystemFileAssociations\";
    private const string RandomFolder = @"\RandomMultimediaManager.RandomFolder";
    private const string OwnerValue = "RmmOwner";
    private static readonly (string Key, string Option, string Label, bool Player)[] FileActions =
    [
        ("01Open", "--open-file", "이 파일 감상", true),
        ("02Random", "--random-file-folder", "이 폴더에서 랜덤 감상", true),
        ("03Manage", "--manage-file", "라이브러리에서 보기", false),
        ("04Add", "--add-file-folder", "이 폴더 추가", false),
        ("05Favorite", "--favorite-file", "즐겨찾기 추가/해제", false),
        ("06Period", "--exclude-for-period", "설정 기간 제외/해제", false),
        ("07Exclude", "--exclude-file", "영구 랜덤 제외/해제", false)
    ];

    // The two original directory verbs keep their marker across repairs and upgrades.
    private static string Owner(string path) => path.EndsWith(RandomFolder, StringComparison.Ordinal)
        ? "RandomMultimediaManager/RandomFolder/1" : "RandomMultimediaManager/ExplorerMenu/1";

    internal static State GetState() => GetState(UserRegistry.ForUser(), CurrentLaunchers());
    internal static void Install() => Apply(UserRegistry.ForUser(), CurrentLaunchers());
    internal static void Remove() => Apply(UserRegistry.ForUser(), null);

    internal sealed record Launchers(string Manager, string Player);

    private static Launchers CurrentLaunchers() => ResolveLaunchers(
        Environment.ProcessPath ?? throw new InvalidOperationException("실행 파일 위치를 확인할 수 없습니다."),
        typeof(ExplorerMenu).Assembly.Location, File.Exists);

    internal static Launchers ResolveLaunchers(string executable, string assembly, Func<string, bool> exists)
    {
        string current = Launcher(executable, assembly);
        string name = Path.GetFileName(executable);
        if (name.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            string dll = Path.Combine(Path.GetDirectoryName(assembly)!, "RandomMultimediaManager.Player.dll");
            return new(current, exists(dll) ? Launcher(executable, dll) : current);
        }

        string directory = Path.GetDirectoryName(executable)!;
        if (name.Equals("RandomMultimediaManager.Player.exe", StringComparison.OrdinalIgnoreCase))
        {
            string manager = Path.Combine(directory, "RandomMultimediaManager.App.exe");
            if (!exists(manager)) throw new InvalidOperationException("같은 폴더에서 관리용 실행 파일을 찾을 수 없습니다.");
            return new(Launcher(manager, ""), current);
        }
        // An App-only development build accepts the same explicit options.
        string player = Path.Combine(directory, "RandomMultimediaManager.Player.exe");
        return new(current, exists(player) ? Launcher(player, "") : current);
    }

    internal static string Launcher(string executable, string assembly)
    {
        static string Quote(string path)
        {
            if (!Path.IsPathFullyQualified(path) || path.Contains('"'))
                throw new InvalidOperationException("탐색기 메뉴에는 실행 파일의 전체 경로가 필요합니다.");
            return "\"" + path.Replace("%", "%%") + "\"";
        }
        string command = Quote(executable);
        if (Path.GetFileName(executable).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            command += " " + Quote(assembly);
        return command;
    }

    internal sealed record Entry(string? Marker, string? Label = null, string? Selection = null, string? Command = null,
        string? MuiVerb = null, string? ExtendedSubCommandsKey = null);

    internal interface IStore
    {
        Entry? Read(string key);
        void Write(string key, Entry? value);
        void Notify();
    }

    private static IEnumerable<(string Key, Entry Value)> Menus(Launchers launch)
    {
        foreach (var (path, argument) in new[] { (@"Directory\shell", "%1"), (@"Directory\Background\shell", "%V") })
        {
            // A final dot prevents a drive root's trailing backslash from escaping the closing quote.
            string random = Classes + path + RandomFolder;
            string add = Classes + path + @"\RandomMultimediaManager.AddFolder";
            yield return (random, new(Owner(random), "이 폴더에서 랜덤 감상", "Single",
                $"{launch.Player} --random-folder \"{argument}\\.\""));
            yield return (add, new(Owner(add), "이 폴더 추가", "Single",
                $"{launch.Manager} --add-folder \"{argument}\\.\""));
        }

        // Explorer resolves ExtendedSubCommandsKey relative to HKCR. Publish the shared
        // verbs before exposing the menu on any extension. Leave its default value unset.
        yield return (Shared, new(Owner(Shared)));
        yield return (Shell, new(Owner(Shell)));
        foreach (var action in FileActions)
        {
            string key = Shell + "\\" + action.Key;
            string launcher = action.Player ? launch.Player : launch.Manager;
            yield return (key, new(Owner(key), Selection: "Single", MuiVerb: action.Label,
                Command: $"{launcher} {action.Option} \"%1\""));
        }
        foreach (string extension in LibraryScanner.TargetExtensions)
        {
            string key = Associations + extension + @"\shell\RandomMultimediaManager";
            yield return (key, new(Owner(key), Selection: "Single", MuiVerb: "Random Multimedia Manager",
                ExtendedSubCommandsKey: FileMenu));
        }
    }

    internal static State GetState(IStore store, Launchers launch)
    {
        bool any = false, complete = true;
        foreach (var (key, expected) in Menus(launch))
        {
            var entry = store.Read(key);
            if (entry is not null && entry.Marker != expected.Marker) return State.Conflict;
            any |= entry is not null;
            complete &= entry == expected;
        }
        return !any ? State.NotInstalled : complete ? State.Installed : State.NeedsRepair;
    }

    // Check every key before the first write. Remove children before their owned parents.
    internal static void Apply(IStore store, Launchers? launch)
    {
        var changes = Menus(launch ?? new("", "")).Select(menu => (menu.Key, Before: store.Read(menu.Key),
            After: launch is null ? null : menu.Value)).Where(change => change.Before != change.After).ToArray();
        if (changes.Any(change => change.Before is { } entry && entry.Marker != Owner(change.Key))) throw Conflict();
        if (changes.Length == 0) return;
        if (launch is null) Array.Reverse(changes);

        int attempted = 0;
        try
        {
            foreach (var change in changes)
            {
                attempted++;
                store.Write(change.Key, change.After);
            }
        }
        catch (Exception error)
        {
            var failures = new List<Exception> { error };
            foreach (var change in changes.Take(attempted).Reverse())
            {
                try
                {
                    var current = store.Read(change.Key);
                    if (current == change.Before) continue;
                    if (current is not null && current.Marker != Owner(change.Key)) throw Conflict();
                    store.Write(change.Key, change.Before);
                }
                catch (Exception rollback) { failures.Add(rollback); }
            }
            if (failures.Count > 1)
                throw new AggregateException("탐색기 메뉴를 원래대로 복구하지 못했습니다. 등록 상태를 다시 확인하세요.", failures);
            throw;
        }
        finally { store.Notify(); }
    }

    private static InvalidOperationException Conflict() =>
        new("같은 위치에 다른 탐색기 메뉴가 있어 변경하지 않았습니다.");

    internal sealed class UserRegistry(RegistryKey root, Action notify) : IStore
    {
        internal static UserRegistry ForUser() =>
            new(Registry.CurrentUser, () => SHChangeNotify(0x08000000, 0, 0, 0)); // SHCNE_ASSOCCHANGED

        public Entry? Read(string path)
        {
            using var key = root.OpenSubKey(path);
            return key is null ? null : Inspect(path, key);
        }

        private static Entry Inspect(string path, RegistryKey key)
        {
            bool menu = path.StartsWith(Associations, StringComparison.Ordinal);
            bool container = path is Shared or Shell;
            bool AllowedChild(string name) => path switch
            {
                Shared => name.Equals("shell", StringComparison.OrdinalIgnoreCase),
                Shell => FileActions.Any(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase)),
                _ => !menu && name.Equals("command", StringComparison.OrdinalIgnoreCase)
            };
            bool AllowedValue(string name) => name == OwnerValue || !container && (
                name == "MultiSelectModel" || (menu && name == "ExtendedSubCommandsKey")
                || name == (menu || path.StartsWith(Shell, StringComparison.Ordinal) ? "MUIVerb" : ""));

            using var command = key.OpenSubKey("command");
            if (key.GetSubKeyNames().Any(n => !AllowedChild(n))
                || key.GetValueNames().Any(n => !AllowedValue(n) || key.GetValueKind(n) != RegistryValueKind.String)
                || command is not null && (command.SubKeyCount != 0 ||
                    command.GetValueNames().Any(n => n != "" || command.GetValueKind(n) != RegistryValueKind.String)))
                return new(null);
            return new(key.GetValue(OwnerValue) as string, key.GetValue("") as string,
                key.GetValue("MultiSelectModel") as string, command?.GetValue("") as string,
                key.GetValue("MUIVerb") as string, key.GetValue("ExtendedSubCommandsKey") as string);
        }

        public void Write(string path, Entry? value)
        {
            using var existing = root.OpenSubKey(path, writable: true);
            if (existing is not null && Inspect(path, existing).Marker != Owner(path)) throw Conflict();
            if (value is null)
            {
                if (existing is null) return;
                existing.DeleteSubKey("command", throwOnMissingSubKey: false);
                root.DeleteSubKey(path, throwOnMissingSubKey: false);
                return;
            }

            using var created = existing is null ? root.CreateSubKey(path) : null;
            // Another application may have populated the key between lookup and creation.
            if (created is not null && (created.ValueCount != 0 || created.SubKeyCount != 0)) throw Conflict();
            var key = existing ?? created!;
            key.SetValue(OwnerValue, Owner(path), RegistryValueKind.String);
            Set(key, "", value.Label);
            Set(key, "MultiSelectModel", value.Selection);
            Set(key, "MUIVerb", value.MuiVerb);
            Set(key, "ExtendedSubCommandsKey", value.ExtendedSubCommandsKey);
            if (value.Command is null) key.DeleteSubKey("command", throwOnMissingSubKey: false);
            else
            {
                using var command = key.CreateSubKey("command");
                Set(command, "", value.Command);
            }
        }

        private static void Set(RegistryKey key, string name, string? value)
        {
            if (value is null) key.DeleteValue(name, throwOnMissingValue: false);
            else key.SetValue(name, value, RegistryValueKind.String);
        }

        public void Notify() => notify();

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
    }
}
