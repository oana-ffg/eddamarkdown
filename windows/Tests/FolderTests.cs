using System.Diagnostics;
using System.IO;
using EddaMarkdown.Files;

namespace EddaMarkdown.Tests;

[TestClass]
public class FolderTests
{
    [TestMethod]
    public void FoldersComeFirstAndNumbersSortByValue()
    {
        using var folder = new TemporaryFolder();
        foreach (var name in new[] { "note 10.md", "note 2.md", "A.TXT", "z/x.md", "b/x.md", "image.png", ".hidden/x.md", ".hidden.md" })
        {
            folder.Write(name, "");
        }
        File.SetAttributes(folder.Write("secret.md", ""), FileAttributes.Hidden);
        CollectionAssert.AreEqual(
            new[] { "b", "z", "A.TXT", "note 2.md", "note 10.md" },
            FolderContents.List(folder.Location).Select(entry => entry.Name).ToArray());
    }

    [TestMethod]
    public void LinksToFoldersAreNotFollowed()
    {
        using var folder = new TemporaryFolder();
        using var outside = new TemporaryFolder();
        outside.Write("secret.png", "");
        var inside = folder.Write("images/cat.png", "");
        MakeJunction(Path.Combine(folder.Location, "link"), outside.Location);

        Assert.AreEqual("images", FolderContents.List(folder.Location).Single().Name);
        Assert.IsTrue(FolderContents.HasFile(folder.Location, inside));
        Assert.IsFalse(FolderContents.HasFile(folder.Location, Path.Combine(folder.Location, @"link\secret.png")));
        Assert.IsFalse(FolderContents.HasFile(folder.Location, Path.Combine(outside.Location, "secret.png")));
        Assert.IsFalse(FolderContents.HasFile(folder.Location, Path.Combine(folder.Location, "images")));
        Directory.Delete(Path.Combine(folder.Location, "link"));
    }

    [TestMethod]
    public void ARowKeepsItsStateWhenItsFolderIsReadAgain()
    {
        using var folder = new TemporaryFolder();
        folder.Write("b/x.md", "");
        folder.Write("m.md", "");
        var node = new FolderNode(folder.Location, isFolder: true, isProject: true) { IsExpanded = true };
        var child = node.Children[0];
        child.IsExpanded = true;
        folder.Write("a/x.md", "");
        folder.Write("c.md", "");
        File.Delete(Path.Combine(folder.Location, "m.md"));
        node.Read();
        CollectionAssert.AreEqual(new[] { "a", "b", "c.md" }, node.Children.Select(row => row.Name).ToArray());
        Assert.AreSame(child, node.Children[1]);
        Assert.IsTrue(child.IsExpanded);
        node.IsExpanded = false;
        Assert.HasCount(1, node.Known());
    }

    [TestMethod]
    public void AMissingFolderIsShownAsUnavailable()
    {
        using var folder = new TemporaryFolder();
        var path = Path.Combine(folder.Location, "drive");
        var node = new FolderNode(path, isFolder: true, isProject: true) { IsExpanded = true };
        Assert.IsFalse(node.IsExpanded);
        Assert.AreEqual("drive (unavailable)", node.Label);
        folder.Write("drive/x.md", "");
        node.Read();
        Assert.AreEqual("drive", node.Label);
        Assert.HasCount(1, node.Children);
    }

    [TestMethod]
    public void QuickOpenFindsEveryWordAndPrefersNames()
    {
        using var folder = new TemporaryFolder();
        folder.Write("Vet/Visits.md", "");
        folder.Write("Archive/Old/Crème vet bills.md", "");
        folder.Write("Other.md", "");
        var unreadable = new List<string>();
        var entries = QuickOpenEntry.Find([folder.Location, folder.Location + "-missing"], unreadable, CancellationToken.None);
        Assert.HasCount(3, entries);
        CollectionAssert.AreEqual(new[] { folder.Location + "-missing" }, unreadable);
        var project = Path.GetFileName(folder.Location);
        CollectionAssert.AreEqual(
            new[] { $@"{project}\Archive\Old\Crème vet bills.md", $@"{project}\Vet\Visits.md" },
            QuickOpenEntry.Filter(entries, "VET").Select(entry => entry.Label).ToArray());
        Assert.HasCount(1, QuickOpenEntry.Filter(entries, "old creme"));
        Assert.IsEmpty(QuickOpenEntry.Filter(entries, "vet nothing"));
        Assert.ThrowsExactly<OperationCanceledException>(
            () => QuickOpenEntry.Find([folder.Location], [], new CancellationToken(canceled: true)));
    }

    [TestMethod]
    [DataRow("a%20b.md#part", @"C:\notes\sub\a b.md")]
    [DataRow("../x/y.md", @"C:\notes\x\y.md")]
    [DataRow("#heading", null)]
    [DataRow("https://a.dev/x", null)]
    [DataRow("javascript:alert(1)", null)]
    [DataRow("file:///C:/Windows/x.md", null)]
    [DataRow("//server/share/x.png", null)]
    [DataRow(@"\\server\share\x.png", null)]
    [DataRow("/%5Cserver/share/x.png", null)]
    [DataRow(@"\\?\C:\x.png", null)]
    [DataRow("a|b?.md", null)]
    public void DestinationsBecomeLocalPaths(string destination, string? expected) =>
        Assert.AreEqual(expected, LocalPath.Resolve(@"C:\notes\sub\note.md", destination));

    [TestMethod]
    public void OnlyWebAndMailAddressesOpenInOtherApps()
    {
        Assert.IsTrue(Shell.IsWebAddress("https://a.dev"));
        Assert.IsTrue(Shell.IsWebAddress("mailto:a@b.dev"));
        Assert.IsFalse(Shell.IsWebAddress("file:///C:/Windows/notepad.exe"));
        Assert.IsFalse(Shell.IsWebAddress("ms-settings:"));
        Assert.IsFalse(Shell.IsWebAddress("a.md"));
    }

    [TestMethod]
    public void PathsFollowTheFolderAroundThem()
    {
        Assert.IsTrue(PathChange.IsWithin(@"C:\Notes\a\b.md", @"c:\notes\A"));
        Assert.IsTrue(PathChange.IsWithin(@"D:\b.md", @"D:\"));
        Assert.IsFalse(PathChange.IsWithin(@"C:\notes\ab.md", @"C:\notes\a"));
        Assert.AreEqual(@"C:\notes\new\b.md", PathChange.Follow(@"C:\notes\old\b.md", @"C:\notes\old", @"C:\notes\new"));
    }

    [TestMethod]
    public void FilesAndFoldersCanBeRenamedAndRecycled()
    {
        using var folder = new TemporaryFolder();
        folder.Write("old/x.md", "");
        folder.Write("taken.md", "");
        var from = Path.Combine(folder.Location, "old");
        var to = Path.Combine(folder.Location, "OLD");
        Shell.Rename(from, to);
        Assert.AreEqual("OLD", FolderContents.List(folder.Location)[0].Name);
        Assert.ThrowsExactly<IOException>(() => Shell.Rename(Path.Combine(to, "x.md"), Path.Combine(folder.Location, "taken.md")));
        Shell.Recycle(to, IntPtr.Zero);
        Assert.IsFalse(Shell.Exists(to));
    }

    [TestMethod]
    public void ChangesByOtherProgramsAreReported() => UserInterface.Run(() =>
    {
        using var folder = new TemporaryFolder();
        folder.Write("a/x.md", "");
        var watcher = new FolderWatcher(System.Windows.Threading.Dispatcher.CurrentDispatcher);
        var changed = new List<string>();
        watcher.Changed += changed.AddRange;
        watcher.Watch([folder.Location], null);
        folder.Write("a/y.md", "");
        UserInterface.WaitFor(() => changed.Contains(Path.Combine(folder.Location, "a")));
        // Watching does not get in the way of other programs.
        Directory.Move(Path.Combine(folder.Location, "a"), Path.Combine(folder.Location, "b"));
        UserInterface.WaitFor(() => changed.Contains(folder.Location));
        watcher.Watch([], null);
    });

    private static void MakeJunction(string link, string target)
    {
        var command = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true };
        using var process = Process.Start(command)!;
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode);
    }
}
