using System.IO;
using System.Runtime.InteropServices;

namespace EddaMarkdown.Files;

internal sealed class FolderEntry(string path, bool isFolder)
{
    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public bool IsFolder { get; } = isFolder;
}

/// <summary>Finds the folders and text files that the app shows.</summary>
internal static class FolderContents
{
    private static readonly HashSet<string> Extensions =
        new([".md", ".markdown", ".mdown", ".mkd", ".txt"], StringComparer.OrdinalIgnoreCase);

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path));

    /// <summary>Lists a folder with subfolders first, in the order that File Explorer uses.</summary>
    public static List<FolderEntry> List(string folder)
    {
        var entries = Read(folder).ToList();
        entries.Sort((x, y) => x.IsFolder == y.IsFolder ? StrCmpLogicalW(x.Name, y.Name) : x.IsFolder ? -1 : 1);
        return entries;
    }

    /// <summary>Finds every file below a folder. Folders that cannot be read are added to a list.</summary>
    public static List<string> FindFiles(string start, List<string> unreadable, CancellationToken cancellation)
    {
        var files = new List<string>();
        var remaining = new Stack<string>([start]);
        while (remaining.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            var folder = remaining.Pop();
            try
            {
                foreach (var entry in Read(folder))
                {
                    if (entry.IsFolder)
                    {
                        remaining.Push(entry.Path);
                    }
                    else
                    {
                        files.Add(entry.Path);
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(folder);
            }
        }
        return files;
    }

    /// <summary>
    /// Whether a path is a file inside a folder. A link on the way could lead anywhere, so it does not count.
    /// </summary>
    public static bool HasFile(string folder, string path)
    {
        var file = new FileInfo(path);
        if (!PathChange.IsWithin(path, folder) || !file.Exists || IsLink(file))
        {
            return false;
        }
        for (var parent = file.Directory; parent is not null && parent.FullName.Length > folder.Length; parent = parent.Parent)
        {
            if (IsLink(parent))
            {
                return false;
            }
        }
        return true;
    }

    private static IEnumerable<FolderEntry> Read(string folder)
    {
        foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            var isFolder = info.Attributes.HasFlag(FileAttributes.Directory);
            var isHidden = info.Attributes.HasFlag(FileAttributes.Hidden) || info.Name.StartsWith(".", StringComparison.Ordinal);
            if (!isHidden && (isFolder ? !IsLink(info) : IsSupported(info.Name)))
            {
                yield return new FolderEntry(info.FullName, isFolder);
            }
        }
    }

    /// <summary>
    /// Whether an entry is a symbolic link or junction. Entries in cloud storage are reparse points too, but not links.
    /// </summary>
    private static bool IsLink(FileSystemInfo entry)
    {
        const uint nameSurrogate = 0x20000000;
        if (!entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return false;
        }
        var search = FindFirstFileW(entry.FullName, out var data);
        if (search == new IntPtr(-1))
        {
            throw new IOException($"{entry.FullName} could not be read.", Marshal.GetHRForLastWin32Error());
        }
        FindClose(search);
        return (data.ReparseTag & nameSurrogate) != 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created;
        public System.Runtime.InteropServices.ComTypes.FILETIME Accessed;
        public System.Runtime.InteropServices.ComTypes.FILETIME Written;
        public uint SizeHigh;
        public uint SizeLow;
        public uint ReparseTag;
        public uint Reserved;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string ShortName;
    }

    [DllImport("shlwapi", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string x, string y);

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr FindFirstFileW(string path, out FindData data);

    [DllImport("kernel32", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr search);
}
