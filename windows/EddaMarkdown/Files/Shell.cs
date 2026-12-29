using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace EddaMarkdown.Files;

/// <summary>Hands files and addresses to Windows.</summary>
internal static class Shell
{
    public static bool IsWebAddress(string destination) =>
        Uri.TryCreate(destination, UriKind.Absolute, out var address)
        && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeMailto);

    public static void OpenWebAddress(string destination) =>
        Process.Start(new ProcessStartInfo(new Uri(destination).AbsoluteUri) { UseShellExecute = true })?.Dispose();

    public static void Reveal(string path) => Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();

    /// <summary>Moves a file or folder to the Recycle Bin. Windows asks first when it can only be deleted for good.</summary>
    public static void Recycle(string path, IntPtr window)
    {
        var operation = new FileOperation
        {
            Window = window,
            Function = Delete,
            From = path + "\0\0",
            Flags = AllowUndo | NoConfirmation | WarnBeforeDestroying,
        };
        var error = SHFileOperationW(ref operation);
        if (operation.Aborted)
        {
            return;
        }
        if (error != 0 || Exists(path))
        {
            throw new IOException($"“{Path.GetFileName(path)}” could not be deleted. {new Win32Exception(error).Message}");
        }
    }

    /// <summary>Renames a file or folder. Unlike the .NET methods, it can also change only the case of a name.</summary>
    public static void Rename(string path, string newPath)
    {
        if (!MoveFileW(path, newPath))
        {
            throw new IOException($"“{Path.GetFileName(path)}” could not be renamed. {new Win32Exception().Message}");
        }
    }

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private const uint Delete = 3;
    private const ushort NoConfirmation = 0x10;
    private const ushort AllowUndo = 0x40;
    private const ushort WarnBeforeDestroying = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public IntPtr Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool Aborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHFileOperationW(ref FileOperation operation);

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileW(string path, string newPath);
}
