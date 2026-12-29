using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using EddaMarkdown.Files;
using EddaMarkdown.Ui;

namespace EddaMarkdown;

internal sealed partial class App : Application
{
    private MainWindow? window;

    public static Theme Theme => field ??= new Theme(Current.Resources);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        // Graphics drivers take more memory than the rest of the app, and text needs no graphics card.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var settingsPath = Path.GetFullPath(SettingsStore.DefaultPath);
        var paths = e.Args.Select(Path.GetFullPath).ToList();
        if (!SingleInstance.Start(settingsPath, paths, Dispatcher, Continue))
        {
            Shutdown();
            return;
        }
        window = new MainWindow(new SettingsStore(settingsPath));
        window.Show();
        window.OpenPaths(paths);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        // Windows then says that this app still has something to do.
        e.Cancel = window?.CanEndSession() == false;
    }

    /// <summary>The app was started again.</summary>
    private void Continue(string[] paths)
    {
        if (window!.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        window.Activate();
        window.OpenPaths(paths);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (window is null)
        {
            // There is nothing to show the message in yet, and nothing to lose.
            MessageBox.Show(e.Exception.Message, "EddaMarkdown could not start", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
        else
        {
            window.Warn($"Something went wrong. Your text is still here. ({e.Exception.Message})");
        }
        e.Handled = true;
    }
}
