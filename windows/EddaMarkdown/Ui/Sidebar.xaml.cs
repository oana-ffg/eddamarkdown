using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using EddaMarkdown.Core;
using EddaMarkdown.Files;

namespace EddaMarkdown.Ui;

/// <summary>The project folders and their documents.</summary>
internal sealed partial class Sidebar : UserControl
{
    private readonly ObservableCollection<FolderNode> projects = [];
    private readonly FolderWatcher watcher;
    private string? current;

    public Sidebar()
    {
        InitializeComponent();
        Tree.ItemsSource = projects;
        NewNoteButton.Click += (_, _) => NewNote();
        SettingsButton.Click += (_, _) => SettingsRequested?.Invoke();
        watcher = new FolderWatcher(Dispatcher);
        watcher.Changed += folders => Reload(node => folders.Contains(node.Path, StringComparer.OrdinalIgnoreCase));
        watcher.Lost += () => Reload(_ => true);
        watcher.Failed += message => Failed?.Invoke(message);
    }

    /// <summary>Asks to open a document. Returns whether it is open now.</summary>
    public event Func<string, bool>? OpenRequested;

    /// <summary>The user chose a document with the mouse or Enter, and wants to work in it.</summary>
    public event Action? Chosen;

    public event Action? SettingsRequested;

    public event Action<FolderNode>? RemoveRequested;

    /// <summary>A file or folder was renamed here.</summary>
    public event Action<string, string>? Moved;

    /// <summary>Asks whether a file or folder can go. The open document could still have text that is not saved.</summary>
    public event Func<string, bool>? DeleteRequested;

    /// <summary>A file or folder was deleted here.</summary>
    public event Action<string>? Deleted;

    /// <summary>Something changed in the folders on screen or in the folder of the open document.</summary>
    public event Action? DiskChanged;

    /// <summary>Something did not work that needs no answer. The message is for the user.</summary>
    public event Action<string>? Failed;

    /// <summary>The open document. Its row stays selected.</summary>
    public string? Current
    {
        get => current;
        set
        {
            current = value;
            SelectCurrent();
            Watch();
        }
    }

    /// <summary>The folder that new notes go in.</summary>
    private string? SelectedFolder =>
        Tree.SelectedItem is FolderNode node ? FolderOf(node)
        : current is not null ? Path.GetDirectoryName(current)
        : projects.FirstOrDefault(project => project.Problem is null)?.Path;

    public void Show(IReadOnlyList<string> folders)
    {
        var known = projects.ToDictionary(project => project.Path);
        projects.Clear();
        foreach (var folder in folders)
        {
            var isKnown = known.TryGetValue(folder, out var project);
            project ??= new FolderNode(folder, isFolder: true, isProject: true);
            projects.Add(project);
            project.IsExpanded |= !isKnown;
        }
        SelectCurrent();
        Watch();
    }

    /// <summary>
    /// Looks at everything again. Folders can be available again, such as after plugging in a drive, or be replaced
    /// by others with the same name, which nothing reports.
    /// </summary>
    public void Refresh()
    {
        foreach (var project in projects.Where(project => project.Problem is not null))
        {
            project.Read();
        }
        watcher.Stop();
        Reload(_ => true);
    }

    public void NewNote() => NewNote(SelectedFolder);

    private static string FolderOf(FolderNode node) => node.IsFolder ? node.Path : Path.GetDirectoryName(node.Path)!;

    private void Watch()
    {
        var folder = current is null ? null : Path.GetDirectoryName(current);
        var isInProject = projects.Any(project => PathChange.IsWithin(folder, project.Path));
        watcher.Watch(projects.Select(project => project.Path).Distinct(), isInProject ? null : folder);
    }

    private void Reload(Func<FolderNode, bool> isAffected)
    {
        foreach (var node in projects.SelectMany(project => project.Known()).Where(node => node.IsExpanded && isAffected(node)).ToList())
        {
            node.Read();
        }
        SelectCurrent();
        Watch();
        DiskChanged?.Invoke();
    }

    private bool IsCurrent(FolderNode node) => string.Equals(node.Path, current, StringComparison.OrdinalIgnoreCase);

    private void SelectCurrent()
    {
        foreach (var node in projects.SelectMany(project => project.Known()).ToList())
        {
            if (!node.IsFolder)
            {
                node.IsSelected = IsCurrent(node);
            }
        }
    }

    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FolderNode { IsFolder: false } node && !IsCurrent(node) && OpenRequested?.Invoke(node.Path) != true)
        {
            // The tree is still in the middle of its change.
            Dispatcher.BeginInvoke(SelectCurrent);
        }
    }

    private void OnRowPressed(object sender, MouseButtonEventArgs e)
    {
        var node = (FolderNode)((FrameworkElement)sender).DataContext;
        ((TreeViewItem)((FrameworkElement)sender).TemplatedParent).Focus();
        if (node.IsFolder)
        {
            node.IsExpanded = !node.IsExpanded;
        }
        else
        {
            Chosen?.Invoke();
        }
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Tree.SelectedItem is not FolderNode node)
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Enter when node.IsFolder:
                node.IsExpanded = !node.IsExpanded;
                break;
            case Key.Enter:
                Chosen?.Invoke();
                break;
            case Key.F2 when !node.IsProject:
                Rename(node);
                break;
            case Key.Delete when !node.IsProject:
                Delete(node);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // The menu key has no mouse position, and means the selected row.
        var isAtMouse = e.CursorLeft >= 0;
        var node = isAtMouse ? (e.OriginalSource as FrameworkElement)?.DataContext as FolderNode : Tree.SelectedItem as FolderNode;
        if (node is null)
        {
            e.Handled = true;
            return;
        }
        var items = Tree.ContextMenu.Items;
        items.Clear();
        if (node.Problem is null)
        {
            Add("New Note", () => NewNote(FolderOf(node)));
            Add("Show in File Explorer", () => Shell.Reveal(node.Path));
        }
        if (node.IsProject)
        {
            Add("Remove from Sidebar", () => RemoveRequested?.Invoke(node));
        }
        else
        {
            Add("Rename…", () => Rename(node));
            Add("Move to Recycle Bin…", () => Delete(node));
        }

        void Add(string title, Action action)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => action();
            items.Add(item);
        }
    }

    private void NewNote(string? folder)
    {
        if (folder is null)
        {
            Failed?.Invoke("Add a project folder first, so that the note has a place.");
            return;
        }
        Attempt(folder, () =>
        {
            var path = OpenDocument.FreePath(Path.Combine(folder, "Untitled.md"));
            EddaCore.Write(path, "", bom: false, expected: null);
            if (OpenRequested?.Invoke(path) == true)
            {
                Chosen?.Invoke();
            }
        });
    }

    /// <summary>Asks for a new name.</summary>
    public void Rename(FolderNode node)
    {
        var name = Dialog.AskForName(Window.GetWindow(this), $"Rename “{node.Name}”", node.Name, "Rename");
        if (name is null || name == node.Name)
        {
            return;
        }
        var folder = Path.GetDirectoryName(node.Path)!;
        Attempt(folder, () =>
        {
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new IOException("A name cannot contain any of these characters: \\ / : * ? \" < > |");
            }
            if (name.EndsWith(".", StringComparison.Ordinal))
            {
                // Windows would leave it out, and the file would have another name than the app thinks.
                throw new IOException("A name cannot end with a period.");
            }
            var path = Path.Combine(folder, name);
            Shell.Rename(node.Path, path);
            Moved?.Invoke(node.Path, path);
        });
    }

    /// <summary>Moves a file or folder to the Recycle Bin after a confirmation.</summary>
    public void Delete(FolderNode node)
    {
        var window = Window.GetWindow(this);
        var detail = node.IsFolder ? "This includes everything in the folder, also files not shown here." : "";
        if (Dialog.Ask(window, $"Move “{node.Name}” to the Recycle Bin?", detail, "Move to Recycle Bin", "Cancel") != 0
            || DeleteRequested?.Invoke(node.Path) == false)
        {
            return;
        }
        Attempt(Path.GetDirectoryName(node.Path)!, () =>
        {
            Shell.Recycle(node.Path, new WindowInteropHelper(window).Handle);
            if (!Shell.Exists(node.Path))
            {
                Deleted?.Invoke(node.Path);
            }
        });
    }

    /// <summary>Changes something in a folder, and shows the result without waiting for Windows to report it.</summary>
    private void Attempt(string folder, Action action)
    {
        try
        {
            action();
        }
        catch (Exception error) when (error is IOException or EddaFileException)
        {
            Dialog.Ask(Window.GetWindow(this), "That did not work", error.Message, "OK");
        }
        Reload(node => string.Equals(node.Path, folder, StringComparison.OrdinalIgnoreCase));
    }
}
