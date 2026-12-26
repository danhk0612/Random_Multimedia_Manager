using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using RandomMultimediaManager.App.Updates;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("SetupVerification")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("Random Multimedia Manager 설치")]
[assembly: AssemblyProduct("Random Multimedia Manager")]
[assembly: AssemblyInformationalVersion(ProductRelease.Tag)]

namespace RandomMultimediaManager.Setup;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            using var process = Process.GetCurrentProcess();
            string channel = $"RandomMultimediaManager-{user.User.Value}-{process.SessionId}";
            using var mutex = new Mutex(false, @"Local\RMM-Setup-" + user.User.Value, out bool first);
            if (!first) throw new InstallationException("이미 실행 중인 설치 창을 확인해 주세요.");
            var installer = new Installer(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                channel, Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            Application.Run(new SetupWindow(installer));
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex is InstallationException ? ex.Message : "설치 창을 열 수 없습니다. Windows 환경과 폴더 권한을 확인하세요.",
                "Random Multimedia Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

internal sealed partial class Installer
{
    private const string Title = "Random Multimedia Manager";

    internal void Launch()
    {
        Process.Start(new ProcessStartInfo(Path.Combine(InstallPath, Manager))
        {
            WorkingDirectory = InstallPath, UseShellExecute = false
        })?.Dispose();
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, IntPtr data, uint flags);
        void GetIDList(); void SetIDList(); void GetDescription();
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetArguments(); void SetArguments(); void GetHotkey(); void SetHotkey();
        void GetShowCmd(); void SetShowCmd(); void GetIconLocation(); void SetIconLocation();
        void SetRelativePath(); void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    private void Shortcut(string directory, string name, string program)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new IOException();
        string path = Path.Combine(directory, name + ".lnk");
        Directory.CreateDirectory(directory);
        var link = (IShellLinkW)new ShellLink();
        try
        {
            string target = Path.Combine(InstallPath, program);
            if (File.Exists(path))
            {
                ((IPersistFile)link).Load(path, 0);
                var existing = new StringBuilder(1024);
                link.GetPath(existing, existing.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH, never resolve the target.
                if (existing.ToString().Equals(target, StringComparison.OrdinalIgnoreCase)) return;
                throw new InstallationException("같은 이름의 바로 가기가 있어 그대로 두었습니다. 연결된 위치를 확인하세요.");
            }
            link.SetPath(target);
            link.SetWorkingDirectory(InstallPath);
            link.SetDescription(name);
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    internal void CreateShortcut() => Shortcut(desktop, Title, Manager);

    private string AddStartMenu()
    {
        if (programs is null) return "";
        bool failed = false;
        try { Shortcut(programs, Title, Manager); }
        catch (Exception) { failed = true; }
        try { Shortcut(programs, "Random Multimedia Player", "RandomMultimediaManager.Player.exe"); }
        catch (Exception) { failed = true; }
        return failed ? "시작 메뉴의 기존 바로 가기나 폴더 권한을 확인하세요. 직접 실행할 위치입니다.\r\n" + InstallPath + "\r\n" : "";
    }

    internal void ShowLicenses()
    {
        var text = new StringBuilder();
        text.AppendLine("설치 시 다음 구성 요소를 공식 배포처에서 직접 받습니다. 각 링크에서 버전과 이용 조건을 확인하세요.").AppendLine();
        text.AppendLine("Microsoft .NET SDK " + Download.Sdk + " (설치 중 임시 사용)");
        text.AppendLine("https://dotnet.microsoft.com/en-us/dotnet_library_license.htm").AppendLine();
        text.AppendLine("NuGet 패키지 · 각 페이지의 라이선스 및 프로젝트 링크 참조");
        foreach (var file in Download.Packages()) text.AppendLine(file.LicensePage);
        text.AppendLine().AppendLine("Random Multimedia Manager · " + Tag);
        using var license = new StreamReader(Download.Resource("LICENSE"));
        text.Append(license.ReadToEnd());
        using var form = new Form
        {
            Text = "구성 요소 및 이용 조건", StartPosition = FormStartPosition.CenterParent,
            Font = SystemFonts.MessageBoxFont, AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(660, 480), MinimizeBox = false, ShowInTaskbar = false
        };
        var content = new RichTextBox { ReadOnly = true, Dock = DockStyle.Fill, Text = text.ToString() };
        content.LinkClicked += (_, e) =>
        {
            if (!Uri.TryCreate(e.LinkText, UriKind.Absolute, out var url) || url.Scheme != "https" ||
                (url.Host != "www.nuget.org" && url.Host != "dotnet.microsoft.com")) return;
            try { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
            catch (Exception) { MessageBox.Show(form, "브라우저에서 링크를 열지 못했습니다. 주소를 복사해 이용하세요."); }
        };
        var close = new Button { Text = "닫기", Dock = DockStyle.Bottom, AutoSize = true, DialogResult = DialogResult.OK };
        form.Controls.Add(content);
        form.Controls.Add(close);
        form.CancelButton = close;
        form.ShowDialog(Form.ActiveForm);
    }
}
