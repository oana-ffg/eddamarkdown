using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using EddaMarkdown.Files;
using EddaMarkdown.Online;
using EddaMarkdown.Ui;

namespace EddaMarkdown;

internal sealed partial class App : Application
{
    private readonly DispatcherTimer daily = new() { Interval = TimeSpan.FromDays(1) };
    private MainWindow? window;
    private Updates? updates;
    private bool isSessionEnding;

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
        var settings = new SettingsStore(settingsPath);
        updates = Updates.ForThisApp();
        window = new MainWindow(settings, updates);
        window.Show();
        window.OpenPaths(paths);
        if (Updates.IsInstalled)
        {
            updates.FinishLast();
        }
        daily.Tick += (_, _) => LookForUpdate();
        daily.Start();
        LookForUpdate();

        async void LookForUpdate()
        {
            if (Updates.IsInstalled && settings.Current.AutomaticUpdates)
            {
                await updates.Check();
            }
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        // Windows then says that this app still has something to do.
        e.Cancel = window?.CanEndSession() == false;
        isSessionEnding = !e.Cancel;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        if (isSessionEnding)
        {
            // Windows could stop the installer halfway. The next start says so, and the next end installs.
            return;
        }
        try
        {
            updates?.Install();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
        {
            MessageBox.Show(error.Message, "EddaMarkdown could not be updated", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
