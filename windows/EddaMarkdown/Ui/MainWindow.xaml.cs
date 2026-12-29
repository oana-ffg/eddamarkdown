using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using EddaMarkdown.Core;
using EddaMarkdown.Files;
using EddaMarkdown.Online;

namespace EddaMarkdown.Ui;

/// <summary>The window with the sidebar and the open document.</summary>
internal sealed partial class MainWindow : Window
{
    private readonly SettingsStore settings;
    private readonly Updates updates;
    private readonly DispatcherTimer autosave = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<string> warnings = [];
    private OpenDocument? document;
    private string? shownProblem;

    public MainWindow(SettingsStore settings, Updates updates)
    {
        (this.settings, this.updates) = (settings, updates);
        InitializeComponent();
        App.Theme.Follow(this);
        App.Theme.Changed += () => Editor.SetPalette(App.Theme.Palette);

        Sidebar.OpenRequested += Open;
        Sidebar.Chosen += () => Editor.Focus();
        Sidebar.SettingsRequested += ShowSettings;
        Sidebar.RemoveRequested += project => settings.Update(values => values.Folders.RemoveAll(folder => folder == project.Path));
        Sidebar.Moved += OnMoved;
        Sidebar.DeleteRequested += path => document is null || !PathChange.IsWithin(document.Location, path) || Leave(deleting: path);
        Sidebar.Deleted += OnDeleted;
        Sidebar.DiskChanged += () => document?.CheckDisk();
        Sidebar.Failed += Warn;
        Editor.LinkFollowed += Follow;
        AddFolderButton.Click += (_, _) => AddFolders();
        autosave.Tick += (_, _) => Save();

        AddShortcut(Key.S, Save);
        AddShortcut(Key.N, Sidebar.NewNote);
        AddShortcut(Key.P, () => new QuickOpen(this, settings.Current.Folders, OpenAndFocus, Warn).Show());
        AddShortcut(Key.OemComma, ShowSettings);
        AddShortcut(Key.OemPlus, () => ChangeFontSize(1));
        AddShortcut(Key.Add, () => ChangeFontSize(1));
        AddShortcut(Key.OemMinus, () => ChangeFontSize(-1));
        AddShortcut(Key.Subtract, () => ChangeFontSize(-1));
        Editor.RegisterSearch(CommandBindings);

        settings.Changed += ApplySettings;
        settings.Failed += Warn;
        updates.Failed += Warn;
        ApplySettings();
        if (settings.Problem is not null)
        {
            Warn(settings.Problem);
        }
        if (settings.Current is { ReopenLast: true, LastFile: { } last } && File.Exists(last))
        {
            Open(last);
        }
    }

    /// <summary>Shows a message, together with earlier ones, until the user dismisses it.</summary>
    public void Warn(string message)
    {
        if (!warnings.Contains(message))
        {
            warnings.Add(message);
        }
        AppNotice.Show(string.Join("\n", warnings), ("Dismiss", () =>
        {
            warnings.Clear();
            AppNotice.Hide();
        }));
    }

    /// <summary>Opens files, and adds folders to the sidebar.</summary>
    public void OpenPaths(IReadOnlyList<string> paths)
    {
        if (ComponentDispatcher.IsThreadModal)
        {
            // The question on screen is about the document that is open now.
            ComponentDispatcher.LeaveThreadModal += OpenLater;
            return;

            void OpenLater(object sender, EventArgs e)
            {
                ComponentDispatcher.LeaveThreadModal -= OpenLater;
                Dispatcher.BeginInvoke(() => OpenPaths(paths));
            }
        }
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                AddFolder(path);
            }
            else
            {
                OpenAndFocus(path);
            }
        }
    }

    /// <summary>Whether Windows can shut down without losing text. Asks nothing, because there is no time for it.</summary>
    public bool CanEndSession() => CanEnd(TrySave);

    /// <summary>Saves without asking anything. Returns whether the window can close without losing text.</summary>
    private bool TrySave()
    {
        Save();
        return document?.IsSaved ?? true;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // This looks at the open document, too.
        Sidebar.Refresh();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        Save();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel |= !CanEnd(() => Leave());
    }

    /// <summary>An error must not end the app together with text that is not saved.</summary>
    private bool CanEnd(Func<bool> leave)
    {
        try
        {
            return leave();
        }
        catch (Exception error)
        {
            Warn($"Something went wrong, so the app stays open. Your text is still here. ({error.Message})");
            return false;
        }
    }

    private void AddShortcut(Key key, Action action)
    {
        var command = new RoutedCommand();
        InputBindings.Add(new KeyBinding(command, key, ModifierKeys.Control));
        CommandBindings.Add(new CommandBinding(command, (_, _) => action()));
    }

    private void ApplySettings()
    {
        var values = settings.Current;
        App.Theme.Choice = values.Theme;
        Editor.FontSize = values.FontSize;
        Editor.ProjectFolders = values.Folders;
        Sidebar.Show(values.Folders);
        ShowWelcome();
    }

    private void ChangeFontSize(int step) => settings.Update(values => values.FontSize += step);

    private void ShowSettings() => new SettingsWindow(this, settings, updates, AddFolders).ShowDialog();

    private void AddFolders()
    {
        foreach (var folder in FolderPicker.Show(this))
        {
            AddFolder(folder);
        }
    }

    private void AddFolder(string path)
    {
        var folder = LocalPath.Normalize(path);
        if (!settings.Current.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            settings.Update(values => values.Folders.Add(folder));
        }
    }

    private void OpenAndFocus(string path)
    {
        if (Open(path))
        {
            Editor.Focus();
        }
    }

    /// <summary>Opens a document, unless the current one has text that is not saved. Returns whether it is open.</summary>
    private bool Open(string path)
    {
        path = LocalPath.Normalize(path);
        if (string.Equals(path, document?.Location, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (!Leave())
        {
            return false;
        }
        try
        {
            Show(new OpenDocument(path));
            return true;
        }
        catch (EddaFileException error)
        {
            Warn($"“{Path.GetFileName(path)}” could not be opened. {error.Message}");
            return false;
        }
    }

    private void Show(OpenDocument? next)
    {
        if (document is not null)
        {
            document.StateChanged -= OnStateChanged;
            document.Rescued -= OnRescued;
            document.Text.UpdateFinished -= OnEdited;
        }
        document = next;
        if (next is not null)
        {
            next.StateChanged += OnStateChanged;
            next.Rescued += OnRescued;
            next.Text.UpdateFinished += OnEdited;
            Editor.Show(next);
        }
        Editor.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        ShowWelcome();
        OnStateChanged();
    }

    /// <summary>Makes sure that the current text can go away. Asks what to do with text that cannot be saved.</summary>
    /// <param name="deleting">The file or folder around the document that is about to be deleted, if any.</param>
    private bool Leave(string? deleting = null)
    {
        if (TrySave())
        {
            return true;
        }
        var leaving = document!;
        var title = $"The text of “{leaving.Name}” may be lost";
        switch (Dialog.Ask(this, title, leaving.Problem ?? "", "Save as a Copy", "Discard Changes", "Go Back"))
        {
            case 0:
                var folder = Path.GetDirectoryName(leaving.Location)!;
                leaving.SaveCopy(deleting is not null && PathChange.IsWithin(folder, deleting) ? Path.GetDirectoryName(deleting)! : folder);
                return leaving.IsSaved;
            case 1:
                return true;
            default:
                return false;
        }
    }

    private void Save()
    {
        autosave.Stop();
        document?.Save();
    }

    private void OnMoved(string from, string to)
    {
        if (document is not null && PathChange.IsWithin(document.Location, from))
        {
            document.MovedTo(PathChange.Follow(document.Location, from, to));
        }
    }

    private void OnDeleted(string path)
    {
        if (document is not null && PathChange.IsWithin(document.Location, path))
        {
            Show(null);
        }
    }

    private void Follow(string destination)
    {
        if (Shell.IsWebAddress(destination))
        {
            Shell.OpenWebAddress(destination);
            return;
        }
        var path = LocalPath.Resolve(document!.Location, destination);
        if (path is not null && !Shell.Exists(path) && File.Exists(path + ".md"))
        {
            // Links in the style of [[Note]] leave the ending out.
            path += ".md";
        }
        if (path is null || !Shell.Exists(path))
        {
            Warn($"This link leads to nothing that can be opened: {destination}");
        }
        else if (File.Exists(path) && FolderContents.IsSupported(path))
        {
            Open(path);
        }
        else
        {
            // Never launched: a note could link to anything.
            Shell.Reveal(path);
        }
    }

    /// <summary>The app may be about to close, so the notice alone could go unseen.</summary>
    private void OnRescued(string message)
    {
        Warn(message);
        Dialog.Ask(this, "Two programs saved the same file at once", message, "OK");
    }

    private void OnEdited(object sender, EventArgs e)
    {
        autosave.Stop();
        if (document!.CanSave)
        {
            autosave.Start();
        }
        ShowState();
    }

    private void OnStateChanged()
    {
        if (document?.CanSave != true)
        {
            autosave.Stop();
        }
        else if (document is { SaveFailure: null, ReadFailure: null } && !autosave.IsEnabled)
        {
            // What failed is not tried again here. Saving changes the folder itself, so it would never end.
            // A pause that has begun is not restarted either, or a busy folder could put off saving forever.
            autosave.Start();
        }
        ShowState();
    }

    private void ShowState()
    {
        Title = document is null ? "EddaMarkdown" : document.IsSaved ? document.Name : $"*{document.Name}";
        if (Sidebar.Current != document?.Location)
        {
            Sidebar.Current = document?.Location;
            if (document is not null)
            {
                Editor.DocumentPath = document.Location;
            }
            settings.RememberFile(document?.Location);
        }
        if (document?.Problem != shownProblem)
        {
            shownProblem = document?.Problem;
            ShowProblem();
        }
    }

    private void ShowProblem()
    {
        if (document?.Problem is not { } problem)
        {
            DocumentNotice.Hide();
            return;
        }
        (string, Action) copy = ("Save as a Copy", () => document.SaveCopy(Path.GetDirectoryName(document.Location)!));
        switch (document.Question)
        {
            case Decision.Conflict:
                DocumentNotice.Show(problem, ("Keep Mine", document.KeepMine), ("Load Theirs", document.LoadTheirs), copy);
                break;
            case Decision.Missing:
                DocumentNotice.Show(problem, ("Save It Again", document.KeepMine));
                break;
            default:
                DocumentNotice.Show(problem, ("Try Again", Save), copy);
                break;
        }
    }

    private void ShowWelcome()
    {
        var hasFolders = settings.Current.Folders.Count > 0;
        Welcome.Visibility = document is null ? Visibility.Visible : Visibility.Collapsed;
        WelcomeText.Text = hasFolders
            ? "Choose a note, or press Ctrl+P to find one."
            : "Add a folder with Markdown files to start.";
        AddFolderButton.Visibility = hasFolders ? Visibility.Collapsed : Visibility.Visible;
    }
}
