namespace RandomMultimediaManager.Player;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var app = new RandomMultimediaManager.App.App { PlayerEntry = true };
        app.InitializeComponent();
        return app.Run();
    }
}
