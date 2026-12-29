using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace EddaMarkdown.Ui;

/// <summary>The folder dialog of Windows. .NET Framework only has an old one without a path field.</summary>
internal static class FolderPicker
{
    private const uint PickFolders = 0x20;
    private const uint OnlyFileSystem = 0x40;
    private const uint AllowMultiple = 0x200;
    private const uint FileSystemPath = 0x80058000;
    private const int Cancelled = unchecked((int)0x800704C7);

    /// <summary>Returns the chosen folders, or none when the user cancels.</summary>
    public static IReadOnlyList<string> Show(Window owner)
    {
        var dialog = (IFileOpenDialog)new FileOpenDialog();
        dialog.GetOptions(out var options);
        dialog.SetOptions(options | PickFolders | OnlyFileSystem | AllowMultiple);
        dialog.SetTitle("Add Folders to the Sidebar");
        var result = dialog.Show(new WindowInteropHelper(owner).Handle);
        if (result == Cancelled)
        {
            return [];
        }
        Marshal.ThrowExceptionForHR(result);

        dialog.GetResults(out var items);
        items.GetCount(out var count);
        var folders = new List<string>();
        for (var i = 0u; i < count; i++)
        {
            items.GetItemAt(i, out var item);
            item.GetDisplayName(FileSystemPath, out var path);
            folders.Add(path);
        }
        return folders;
    }

    [ComImport]
    [Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
    private class FileOpenDialog;

    // The methods have to be in the order of the C interface, up to the last one that is used.
    [ComImport]
    [Guid("D57C7288-D4AD-4768-BE02-9D969532D960")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig]
        int Show(IntPtr owner);
        void SetFileTypes(uint count, IntPtr types);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IntPtr folder);
        void SetFolder(IntPtr folder);
        void GetFolder(out IntPtr folder);
        void GetCurrentSelection(out IntPtr item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IShellItem item);
        void AddPlace(IntPtr item, uint position);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
        void Close(int result);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr filter);
        void GetResults(out IShellItemArray items);
    }

    [ComImport]
    [Guid("B63EA76D-1F85-456F-A19C-48159EFA858B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid type, out IntPtr result);
        void GetPropertyStore(uint flags, ref Guid type, out IntPtr store);
        void GetPropertyDescriptionList(IntPtr key, ref Guid type, out IntPtr list);
        void GetAttributes(uint flags, uint mask, out uint attributes);
        void GetCount(out uint count);
        void GetItemAt(uint index, out IShellItem item);
    }

    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid type, out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
}
