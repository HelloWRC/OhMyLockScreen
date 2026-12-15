using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.UI.Xaml;

namespace VideoBackgroundPreview;

public sealed partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Report("FAIL: " + e.Exception);
    }

    internal static void Report(string line) =>
        File.AppendAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "report.txt"), line + Environment.NewLine);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (Window.Current.Content != null)
        {
            Window.Current.Activate();
            return;
        }
        File.WriteAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "report.txt"), "Starting\n");
        Window.Current.Content = new PlaybackPage();
        Window.Current.Activate();
    }
}
