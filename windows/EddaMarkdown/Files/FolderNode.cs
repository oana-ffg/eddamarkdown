using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace EddaMarkdown.Files;

/// <summary>A row of the sidebar. Folders know their contents only while they are expanded.</summary>
internal sealed class FolderNode(string path, bool isFolder, bool isProject) : INotifyPropertyChanged
{
    /// <summary>Stands in for contents that are not read yet, so that the row can expand. It is never visible.</summary>
    private static readonly FolderNode Unread = new("", isFolder: false, isProject: false);

    private bool isExpanded;
    private bool isSelected;
    private string? problem;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path { get; } = path;

    /// <summary>The name. A drive has none, so it shows its path.</summary>
    public string Name { get; } = System.IO.Path.GetFileName(path) is { Length: > 0 } name ? name : path;

    public bool IsFolder { get; } = isFolder;

    public bool IsProject { get; } = isProject;

    public ObservableCollection<FolderNode> Children { get; } = isFolder ? [Unread] : [];

    /// <summary>Why the folder could not be read the last time.</summary>
    public string? Problem
    {
        get => problem;
        private set
        {
            Set(ref problem, value);
            Notify(nameof(Label));
            Notify(nameof(Hint));
        }
    }

    public string Label => Problem is null ? Name : $"{Name} (unavailable)";

    public string Hint => Problem ?? Path;

    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (!IsFolder || value == isExpanded)
            {
                return;
            }
            if (value)
            {
                Read();
            }
            else
            {
                Drop();
            }
        }
    }

    public bool IsSelected
    {
        get => isSelected;
        set => Set(ref isSelected, value);
    }

    /// <summary>This row and all rows below it that are read.</summary>
    public IEnumerable<FolderNode> Known() => IsExpanded ? Children.SelectMany(child => child.Known()).Prepend(this) : [this];

    /// <summary>Reads the contents from disk. Rows that are still there stay as they are.</summary>
    public void Read()
    {
        List<FolderEntry> entries;
        try
        {
            entries = FolderContents.List(Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Drop();
            Problem = error.Message;
            return;
        }
        Problem = null;
        Children.Remove(Unread);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var known = IndexOf(entry, from: i);
            if (known < 0)
            {
                Children.Insert(i, new FolderNode(entry.Path, entry.IsFolder, isProject: false));
            }
            else if (known > i)
            {
                Children.Move(known, i);
            }
        }
        while (Children.Count > entries.Count)
        {
            Children.RemoveAt(Children.Count - 1);
        }
        Set(ref isExpanded, true, nameof(IsExpanded));
    }

    private int IndexOf(FolderEntry entry, int from)
    {
        for (var i = from; i < Children.Count; i++)
        {
            if (Children[i].Path == entry.Path && Children[i].IsFolder == entry.IsFolder)
            {
                return i;
            }
        }
        return -1;
    }

    private void Drop()
    {
        Set(ref isExpanded, false, nameof(IsExpanded));
        Children.Clear();
        Children.Add(Unread);
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            Notify(name);
        }
    }

    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
