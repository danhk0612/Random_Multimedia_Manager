using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App.Views;

internal sealed record FolderDraft(WindowsPath Folder, Guid? CategoryId, string Name, MediaType Type, bool Recursive);

public partial class FolderSetupView : UserControl
{
    private string suggestedName = "";
    private bool playAfterScan;
    private bool fileRequest;
    internal event Action? Submit;
    internal event Action? Cancel;
    internal event Action? Return;
    internal event Action? Edit;
    internal event Action? Play;

    public FolderSetupView() => InitializeComponent();

    internal void Begin(IEnumerable<Category> categories, WindowsPath? folder, bool play,
        MediaType? preferredType = null, string? requestedFile = null)
    {
        playAfterScan = play;
        fileRequest = requestedFile is not null;
        FolderPath.IsReadOnly = fileRequest;
        Choose.IsEnabled = Comic.IsEnabled = Video.IsEnabled = !fileRequest;
        StartAvailable.Content = fileRequest ? "선택한 파일로 계속" : "감상 시작";
        Heading.Text = playAfterScan ? "이 폴더에서 랜덤 감상" : "폴더 추가";
        Introduction.Text = playAfterScan
            ? "아직 활성 분류에 연결되지 않은 폴더입니다. 분류에 등록하고 스캔한 뒤 감상 기록을 저장합니다."
            : "분류를 새로 만들거나 기존 분류에 연결하세요. 선택한 종류의 파일만 목록에 추가합니다.";
        Destination.Items.Clear();
        Destination.Items.Add(new ComboBoxItem { Content = "새 분류 만들기" });
        foreach (var category in categories.Where(c => c.IsEnabled && (!fileRequest || c.MediaType == preferredType)))
        {
            string kind = category.MediaType == MediaType.Comic ? "만화" : "영상";
            Destination.Items.Add(new ComboBoxItem { Tag = category, Content = $"{category.Name}  ·  {kind}" });
        }
        ChooseCategory.Visibility = Destination.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (!play && Destination.Items.Count == 1)
            Introduction.Text = "감상할 폴더와 파일 종류를 고르세요. 분류 이름은 나중에 바꿀 수 있습니다.";
        Destination.SelectedIndex = 0;
        Recursive.IsChecked = true;
        if (preferredType == MediaType.Video) Video.IsChecked = true;
        else Comic.IsChecked = true;
        if (requestedFile is not null)
        {
            Heading.Text = "먼저 폴더를 분류에 등록하세요";
            Introduction.Text = $"{requestedFile}\n폴더를 등록하고 스캔한 뒤 선택한 파일에만 요청을 적용합니다.";
        }
        CategoryName.Clear();
        suggestedName = "";
        FolderPath.Text = folder?.Path ?? "";
        FolderPath.ToolTip = fileRequest ? folder?.Path : null;
        if (fileRequest) FolderPath.CaretIndex = FolderPath.Text.Length;
        SuggestName();
        Scroll.ScrollToTop();
        ShowResult("", registered: false);
        if (folder is null) Choose.Focus();
        else if (ChooseCategory.IsVisible) Destination.Focus();
        else if (fileRequest) CategoryName.Focus();
        else if (preferredType == MediaType.Video) Video.Focus();
        else Comic.Focus();
    }

    // Explorer's “Copy as path” includes the surrounding quotes.
    private string EnteredPath => FolderPath.Text is { Length: >= 2 } path && path[0] == '"' && path[^1] == '"'
        ? path[1..^1] : FolderPath.Text;

    internal FolderDraft ReadDraft()
    {
        var folder = WindowsPath.Normalize(EnteredPath);
        var existing = (Destination.SelectedItem as ComboBoxItem)?.Tag as Category;
        string name = existing?.Name ?? CategoryName.Text.Trim();
        if (name.Length is < 1 or > 100) throw new ArgumentException("분류 이름을 1~100자로 입력하세요.");
        return new(folder, existing?.Id, name, existing?.MediaType ?? (Video.IsChecked == true ? MediaType.Video : MediaType.Comic),
            Recursive.IsChecked == true);
    }

    internal void ShowBusy(string message)
    {
        Fields.IsEnabled = Back.IsEnabled = false;
        Confirm.Visibility = Manage.Visibility = StartAvailable.Visibility = Visibility.Collapsed;
        CancelScan.IsEnabled = true;
        CancelScan.Visibility = Progress.Visibility = Visibility.Visible;
        Status.Text = message;
    }

    internal void ShowResult(string message, bool registered, bool playable = false)
    {
        Progress.Visibility = CancelScan.Visibility = Visibility.Collapsed;
        Confirm.Visibility = Visibility.Visible;
        StartAvailable.Visibility = playable ? Visibility.Visible : Visibility.Collapsed;
        Manage.Visibility = registered ? Visibility.Visible : Visibility.Collapsed;
        Back.IsEnabled = true;
        Fields.IsEnabled = !registered;
        Confirm.Content = registered ? "스캔 다시 시도" : fileRequest ? "등록하고 계속"
            : playAfterScan ? "등록하고 랜덤 감상" : "등록하고 스캔";
        Status.Text = message;
    }

    internal static string? ChooseDirectory(Window owner, string title)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        if (ChooseDirectory(Window.GetWindow(this), "감상할 폴더를 선택하세요") is { } path) FolderPath.Text = path;
    }

    private void PathChanged(object sender, TextChangedEventArgs e) => SuggestName();

    private void SuggestName()
    {
        if (CategoryName is null || (CategoryName.Text.Length != 0 && CategoryName.Text != suggestedName)) return;
        var name = Path.GetFileName(EnteredPath.TrimEnd('\\', '/'));
        if (name.Length > 100) name = name[..(char.IsHighSurrogate(name[99]) ? 99 : 100)];
        CategoryName.Text = suggestedName = name;
    }

    private void DestinationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NewCategory is not null)
            NewCategory.Visibility = Destination.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !Back.IsEnabled || Destination.IsDropDownOpen) return;
        e.Handled = true;
        Return?.Invoke();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => Return?.Invoke();
    private void Confirm_Click(object sender, RoutedEventArgs e) => Submit?.Invoke();
    private void StartAvailable_Click(object sender, RoutedEventArgs e) => Play?.Invoke();
    private void Manage_Click(object sender, RoutedEventArgs e) => Edit?.Invoke();
    private void CancelScan_Click(object sender, RoutedEventArgs e)
    {
        CancelScan.IsEnabled = false;
        Status.Text = "진행 중인 작업이 끝나면 중지합니다.";
        Cancel?.Invoke();
    }
}
