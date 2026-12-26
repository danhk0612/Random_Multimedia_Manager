using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RandomMultimediaManager.Setup;

internal sealed class SetupWindow : Form
{
    private const int ContentWidth = 480;
    private readonly Installer installer;
    private readonly bool updating;
    private readonly Label heading = Paragraph("");
    private readonly Label information = Paragraph(
        "Microsoft와 NuGet.org에서 .NET SDK 10.0.401과 필요한 패키지를 받아 이 PC에서 관리 프로그램과 재생 프로그램을 만듭니다. 시작 메뉴에 관리·재생 바로 가기를 추가합니다.\r\n\r\n" +
        "첫 설치 시 약 647 MB를 받습니다. 여유 공간 5 GB가 필요합니다.\r\n\r\n" +
        "구버전을 쓰셨다면 ‘종료’를 누르고 다음 폴더를 백업하세요.\r\n" +
        "%LOCALAPPDATA%\\RandomMultimediaManager\r\n" +
        "첫 실행 후에는 구버전에서 기록을 열 수 없습니다.");
    private readonly Button licenses = Command("구성 요소와 이용 조건 보기(&L)");
    private readonly CheckBox cache = Option("다음 업데이트를 위해 새로 받은 파일 보관(&K)");
    private readonly Label status = Paragraph("");
    private readonly ProgressBar progress = new() { Width = ContentWidth, Height = 16, AccessibleName = "설치 진행률" };
    private readonly CheckBox shortcut = Option("바탕 화면에 관리 프로그램 바로 가기 만들기(&S)");
    private readonly CheckBox launch = Option("관리 프로그램 열기(&R)");
    private readonly Button primary = Command("");
    private readonly Button cancel = Command("취소");
    private CancellationTokenSource preparing;
    private TaskCompletionSource<bool> retry;
    private bool running;
    private bool completed;

    internal SetupWindow(Installer installer)
    {
        this.installer = installer;
        updating = installer.IsInstalled;
        SuspendLayout();
        Text = "Random Multimedia Manager " + (updating ? "업데이트" : "설치");
        Font = SystemFonts.MessageBoxFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = ShowIcon = false;

        var body = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            ColumnCount = 1, Padding = new Padding(16)
        };
        heading.Text = "Random Multimedia Manager " + installer.Tag;
        heading.Font = new Font(Font, FontStyle.Bold);
        cache.Checked = installer.Cached;
        launch.Checked = true;
        body.Controls.Add(heading);
        body.Controls.Add(Paragraph("설치 위치"));
        body.Controls.Add(new TextBox
        {
            Text = installer.InstallPath, ReadOnly = true, AccessibleName = "설치 위치",
            Width = ContentWidth, Margin = new Padding(3, 0, 3, 8)
        });
        body.Controls.Add(information);
        body.Controls.Add(licenses);
        body.Controls.Add(cache);
        body.Controls.Add(status);
        body.Controls.Add(progress);
        body.Controls.Add(shortcut);
        body.Controls.Add(launch);
        var actions = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Right,
            WrapContents = false, Margin = new Padding(0, 14, 0, 0)
        };
        actions.Controls.Add(primary);
        actions.Controls.Add(cancel);
        body.Controls.Add(actions);
        Controls.Add(body);

        AcceptButton = primary;
        CancelButton = cancel;
        cancel.DialogResult = DialogResult.None;
        cancel.Click += (_, _) => Close();
        licenses.Click += (_, _) =>
        {
            try { installer.ShowLicenses(); }
            catch (Exception ex) { ShowStatus(Describe(ex, "이용 조건을 열 수 없습니다. 설치 파일을 다시 확인하세요.")); }
        };
        primary.Click += Apply;
        ShowOptions("");
        ResumeLayout(true);
    }

    private static Label Paragraph(string text) => new()
    {
        Text = text, UseMnemonic = false, AutoSize = true,
        MaximumSize = new Size(ContentWidth, 0), Margin = new Padding(3, 6, 3, 4)
    };

    private static Button Command(string text) => new()
    {
        Text = text, AutoSize = true, UseVisualStyleBackColor = true,
        MinimumSize = new Size(88, 30), Padding = new Padding(6, 1, 6, 1)
    };

    private static CheckBox Option(string text) => new()
    {
        Text = text, AutoSize = true, UseVisualStyleBackColor = true, Margin = new Padding(3, 8, 3, 3)
    };

    private static string Describe(Exception ex, string fallback) =>
        ex is InstallationException ? ex.Message : fallback;

    private void ShowStatus(string message)
    {
        status.Text = message;
        status.Visible = !string.IsNullOrEmpty(message);
    }

    private void ShowOptions(string message)
    {
        progress.Visible = false;
        cache.Visible = information.Visible = licenses.Visible = cancel.Visible = !completed;
        shortcut.Visible = launch.Visible = completed;
        primary.Text = completed ? "마침(&F)" : updating ? "동의하고 업데이트(&U)" : "동의하고 설치(&I)";
        cache.Enabled = licenses.Enabled = primary.Enabled = cancel.Enabled = true;
        ShowStatus(message);
        ActiveControl = primary;
    }

    private async void Apply(object sender, EventArgs args)
    {
        if (retry != null)
        {
            retry.TrySetResult(true);
            return;
        }
        if (running) return;
        if (completed)
        {
            Finish();
            return;
        }

        running = true;
        cache.Enabled = licenses.Enabled = primary.Enabled = false;
        progress.Value = 0;
        progress.Visible = true;
        ShowStatus("설치를 준비하고 있습니다.");
        IDisposable prepared = null;
        string message = "";
        bool cancelled = false;
        try
        {
            using (var source = new CancellationTokenSource())
            {
                preparing = source;
                bool keep = cache.Checked;
                IProgress<(int Percent, string Text)> updates = new Progress<(int Percent, string Text)>(update =>
                {
                    if (preparing != source || source.IsCancellationRequested) return;
                    progress.Value = Math.Max(0, Math.Min(100, update.Percent));
                    ShowStatus(update.Text);
                });
                prepared = await Task.Run(() => installer.Prepare(keep, (n, text) => updates.Report((n, text)), source.Token));
                source.Token.ThrowIfCancellationRequested();
            }
            preparing = null;
            message = await CommitAsync();
            completed = true;
            progress.Value = 100;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            message = Describe(ex, "설치를 마치지 못했습니다. 디스크 여유 공간과 폴더 쓰기 권한을 확인한 뒤 다시 시도하세요.");
        }
        finally
        {
            preparing = null;
            if (prepared != null)
            {
                cancel.Enabled = primary.Enabled = false;
                ShowStatus("임시 파일을 정리하고 있습니다.");
                try { await Task.Run(prepared.Dispose); }
                catch (Exception) { message += "\r\n일부 임시 파일을 정리하지 못했습니다."; }
            }
            running = false;
        }

        if (cancelled)
        {
            Close();
            return;
        }
        if (completed)
        {
            heading.Text = updating ? "업데이트를 마쳤습니다." : "설치를 마쳤습니다.";
        }
        ShowOptions(message);
    }

    private async Task<string> CommitAsync()
    {
        while (true)
        {
            primary.Enabled = cancel.Enabled = false;
            ShowStatus("프로그램 파일을 설치하고 있습니다. 잠시 기다려 주세요.");
            try { return await Task.Run(installer.Commit); }
            catch (InstallBusyException ex)
            {
                // 프로그램을 종료하는 동안 준비한 파일을 보존하고 설치만 재시도한다.
                retry = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                ShowStatus(ex.Message);
                primary.Text = "다시 시도(&T)";
                primary.Enabled = cancel.Enabled = true;
                primary.Focus();
                bool resume = await retry.Task;
                retry = null;
                if (!resume) throw new OperationCanceledException();
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (running)
        {
            e.Cancel = true;
            if (preparing != null && !preparing.IsCancellationRequested)
            {
                cancel.Enabled = false;
                ShowStatus("설치를 취소하고 있습니다.");
                preparing.Cancel();
            }
            else if (retry != null)
            {
                retry.TrySetResult(false);
            }
        }
        base.OnFormClosing(e);
    }

    private void Finish()
    {
        try
        {
            if (shortcut.Checked)
            {
                installer.CreateShortcut();
                shortcut.Checked = shortcut.Enabled = false;
            }
            if (launch.Checked) installer.Launch();
            Close();
        }
        catch (Exception ex)
        {
            ShowStatus(Describe(ex, shortcut.Checked ? "바로 가기를 만들 수 없습니다." : "관리 프로그램을 실행할 수 없습니다.") +
                "\r\n다시 시도하거나 해당 항목의 선택을 해제한 뒤 마침을 누르세요.");
        }
    }
}
