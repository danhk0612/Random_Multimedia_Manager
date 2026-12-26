using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RandomMultimediaManager.App.Lifecycle;

internal static class ExplorerMenu
{
    internal enum State { NotInstalled, Installed, NeedsRepair, Conflict }

    private const string Verb = "RandomMultimediaManager.RandomFolder";
    private const string Owner = "RandomMultimediaManager/RandomFolder/1";
    private const string OwnerValue = "RmmOwner";
    private static readonly (string Key, string Argument)[] Menus =
    [
        (@"Software\Classes\Directory\shell\" + Verb, "%1"),
        (@"Software\Classes\Directory\Background\shell\" + Verb, "%V")
    ];

    internal static State GetState() => GetState(new UserRegistry(), CurrentLauncher());
    internal static void Install() => Apply(new UserRegistry(), CurrentLauncher());
    internal static void Remove() => Apply(new UserRegistry(), null);

    private static string CurrentLauncher() => Launcher(
        Environment.ProcessPath ?? throw new InvalidOperationException("실행 파일 위치를 확인할 수 없습니다."),
        typeof(ExplorerMenu).Assembly.Location);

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

    internal sealed record Entry(string? Marker, string? Label, string? Selection, string? Command);
    internal interface IStore
    {
        Entry? Read(string key);
        void Write(string key, Entry? value);
        void Notify();
    }

    // A final dot prevents a drive root's trailing backslash from escaping the closing quote.
    private static Entry Expected(string launcher, string argument) =>
        new(Owner, "이 폴더에서 랜덤 감상", "Single", $"{launcher} --random-folder \"{argument}\\.\"");

    internal static State GetState(IStore store, string launcher)
    {
        var entries = Menus.Select(menu => store.Read(menu.Key)).ToArray();
        if (entries.All(e => e is null)) return State.NotInstalled;
        if (entries.Any(e => e is { Marker: not Owner })) return State.Conflict;
        return entries.SequenceEqual(Menus.Select(menu => Expected(launcher, menu.Argument)))
            ? State.Installed : State.NeedsRepair;
    }

    // Preflight both verbs before the first write. A failed second write must not leave
    // the two launchers pointing to different application versions.
    internal static void Apply(IStore store, string? launcher)
    {
        var changes = Menus.Select(menu => (menu.Key, Before: store.Read(menu.Key),
            After: launcher is null ? null : Expected(launcher, menu.Argument)))
            .Where(change => change.Before != change.After).ToArray();
        if (changes.Any(change => change.Before is { Marker: not Owner })) throw Conflict();
        if (changes.Length == 0) return;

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
                    if (current is { Marker: not Owner }) throw Conflict();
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

    private sealed class UserRegistry : IStore
    {
        public Entry? Read(string path)
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            return key is null ? null : Inspect(key);
        }

        private static Entry Inspect(RegistryKey key)
        {
            using var command = key.OpenSubKey("command");
            if (key.GetSubKeyNames().Any(n => !n.Equals("command", StringComparison.OrdinalIgnoreCase))
                || key.GetValueNames().Any(n => n is not ("" or OwnerValue or "MultiSelectModel")
                    || key.GetValueKind(n) != RegistryValueKind.String)
                || command is not null && (command.SubKeyCount != 0 ||
                    command.GetValueNames().Any(n => n != "" || command.GetValueKind(n) != RegistryValueKind.String)))
                return new(null, null, null, null);
            return new(key.GetValue(OwnerValue) as string, key.GetValue("") as string,
                key.GetValue("MultiSelectModel") as string, command?.GetValue("") as string);
        }

        public void Write(string path, Entry? value)
        {
            using var existing = Registry.CurrentUser.OpenSubKey(path, writable: true);
            if (existing is not null && Inspect(existing).Marker != Owner) throw Conflict();
            if (value is null)
            {
                if (existing is null) return;
                existing.DeleteSubKey("command", throwOnMissingSubKey: false);
                Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false);
                return;
            }

            using var created = existing is null ? Registry.CurrentUser.CreateSubKey(path) : null;
            // Another application may have populated the key between lookup and creation.
            if (created is not null && (created.ValueCount != 0 || created.SubKeyCount != 0)) throw Conflict();
            var key = existing ?? created!;
            key.SetValue(OwnerValue, Owner, RegistryValueKind.String);
            Set(key, "", value.Label);
            Set(key, "MultiSelectModel", value.Selection);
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

        public void Notify() => SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED, SHCNF_IDLIST

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
    }
}
