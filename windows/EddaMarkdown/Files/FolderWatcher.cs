using System.IO;
using System.Windows.Threading;

namespace EddaMarkdown.Files;

/// <summary>Reports the folders in which other programs, or this one, changed something.</summary>
internal sealed class FolderWatcher(Dispatcher dispatcher)
{
    /// <summary>Changes often come in bursts, such as when a program syncs or saves many files.</summary>
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(200);

    private readonly Dictionary<(string Folder, bool WithSubfolders), FileSystemWatcher> watchers = [];
    private readonly HashSet<string> changed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The folders with changes. Raised on the dispatcher's thread.</summary>
    public event Action<IReadOnlyCollection<string>>? Changed;

    /// <summary>Changes were missed, so anything can be different. Raised on the dispatcher's thread.</summary>
    public event Action? Lost;

    /// <summary>A folder cannot be watched. The message is for the user.</summary>
    public event Action<string>? Failed;

    /// <summary>
    /// Watches the project folders with everything below them, and one other folder without its subfolders.
    /// Watching each expanded folder instead would stop other programs from renaming the folders around it.
    /// </summary>
    public void Watch(IEnumerable<string> projectFolders, string? otherFolder)
    {
        var wanted = projectFolders.Select(folder => (folder, true)).ToList();
        if (otherFolder is not null)
        {
            wanted.Add((otherFolder, false));
        }
        foreach (var old in watchers.Keys.Except(wanted).ToList())
        {
            Remove(old);
        }
        foreach (var key in wanted.Except(watchers.Keys).Where(key => Directory.Exists(key.Item1)).ToList())
        {
            try
            {
                Add(key);
            }
            catch (Exception error) when (error is IOException or ArgumentException)
            {
                Remove(key);
                Failed?.Invoke($"Changes that other programs make in {key.Item1} are not shown. {error.Message}");
            }
        }
    }

    /// <summary>Forgets all folders. A watcher stays with a folder that was moved, also when there is a new one in its place.</summary>
    public void Stop()
    {
        foreach (var key in watchers.Keys.ToList())
        {
            Remove(key);
        }
    }

    private void Add((string Folder, bool WithSubfolders) key)
    {
        var watcher = new FileSystemWatcher(key.Folder)
        {
            IncludeSubdirectories = key.WithSubfolders,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
            InternalBufferSize = 64 * 1024,
        };
        watcher.Created += OnChanged;
        watcher.Deleted += OnChanged;
        watcher.Changed += OnChanged;
        watcher.Renamed += OnChanged;
        // Too many changes at once, or the folder itself is gone.
        watcher.Error += (_, _) => dispatcher.BeginInvoke(() =>
        {
            Remove(key);
            Lost?.Invoke();
        });
        watchers[key] = watcher;
        watcher.EnableRaisingEvents = true;
    }

    private void Remove((string Folder, bool WithSubfolders) key)
    {
        if (watchers.TryGetValue(key, out var watcher))
        {
            watcher.Dispose();
            watchers.Remove(key);
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs e)
    {
        lock (changed)
        {
            if (changed.Count == 0)
            {
                Task.Delay(Delay).ContinueWith(_ => dispatcher.BeginInvoke(Report), TaskScheduler.Default);
            }
            changed.Add(Path.GetDirectoryName(e.FullPath)!);
        }
    }

    private void Report()
    {
        string[] folders;
        lock (changed)
        {
            folders = [.. changed];
            changed.Clear();
        }
        Changed?.Invoke(folders);
    }
}
