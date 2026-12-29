using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using EddaMarkdown.Files;
using EddaMarkdown.Online;
using EddaMarkdown.Ui;

namespace EddaMarkdown.Tests;

[TestClass]
public class WindowTests
{
    [TestMethod]
    public void TheLastNoteOpensAndIsSavedAfterAPause() => WithWindow((window, folder) =>
    {
        Assert.AreEqual("note.md", window.Title);
        window.Editor.Document.Insert(0, "x");
        Assert.AreEqual("*note.md", window.Title);
        UserInterface.WaitFor(() => window.Title == "note.md");
        Assert.AreEqual("xoriginal", File.ReadAllText(Path.Combine(folder.Location, "note.md")));
    });

    [TestMethod]
    public void OtherFilesDoNotPutOffSaving() => WithWindow((window, folder) =>
    {
        window.Editor.Document.Insert(0, "x");
        var number = 0;
        UserInterface.WaitFor(() =>
        {
            folder.Write("busy.md", $"{number++}");
            return window.Title == "note.md";
        });
        Assert.AreEqual("xoriginal", File.ReadAllText(Path.Combine(folder.Location, "note.md")));
    });

    [TestMethod]
    public void AFailedSaveIsTriedAgainOnlyAfterAnEdit() => WithWindow((window, folder) =>
    {
        var path = Path.Combine(folder.Location, "note.md");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            window.Editor.Document.Insert(0, "x");
            UserInterface.WaitFor(() => window.DocumentNotice.IsVisible);
        }
        folder.Write("busy.md", "another file");
        var patience = Stopwatch.StartNew();
        UserInterface.WaitFor(() => patience.ElapsedMilliseconds > 2500);
        Assert.IsTrue(window.DocumentNotice.IsVisible);
        Assert.AreEqual("original", File.ReadAllText(path));
        window.Editor.Document.Insert(0, "y");
        UserInterface.WaitFor(() => window.Title == "note.md");
        Assert.AreEqual("yxoriginal", File.ReadAllText(path));
        Assert.IsFalse(window.DocumentNotice.IsVisible);
    });

    [TestMethod]
    public void AFileThatIsNoTextAnyMoreIsNotSavedAgainAndAgain() => WithWindow((window, folder) =>
    {
        window.Editor.Document.Insert(0, "x");
        File.WriteAllBytes(Path.Combine(folder.Location, "note.md"), [0xFF]);
        UserInterface.WaitFor(() => window.DocumentNotice.IsVisible);
        // Every attempt makes a folder.
        var attempts = 0;
        using var watcher = new FileSystemWatcher(folder.Location, ".edda-*") { EnableRaisingEvents = true };
        watcher.Created += (_, _) => Interlocked.Increment(ref attempts);
        var patience = Stopwatch.StartNew();
        UserInterface.WaitFor(() => patience.ElapsedMilliseconds > 3000);
        // The edit itself may lead to one.
        Assert.IsLessThanOrEqualTo(1, attempts);
        folder.Write("note.md", "original");
        UserInterface.WaitFor(() => window.Title == "note.md");
    });

    [TestMethod]
    public void ASaveThatFailsWhenTheFileIsBackWaitsForTheUser() => WithWindow((window, folder) =>
    {
        window.Editor.Document.Insert(0, "mine ");
        var (path, aside) = (Path.Combine(folder.Location, "note.md"), Path.Combine(folder.Location, "aside"));
        File.Move(path, aside);
        UserInterface.WaitFor(() => window.DocumentNotice.IsVisible);
        File.Move(aside, path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.IsFalse(window.CanEndSession());
        }
        var patience = Stopwatch.StartNew();
        UserInterface.WaitFor(() => patience.ElapsedMilliseconds > 2000);
        Assert.AreEqual("original", File.ReadAllText(path));
        window.Editor.Document.Insert(0, "all ");
        UserInterface.WaitFor(() => window.Title == "note.md");
        Assert.AreEqual("all mine original", File.ReadAllText(path));
    });

    [TestMethod]
    public void ANameThatCannotBeSentDoesNotOpenAnother() => UserInterface.Run(() =>
    {
        var settings = Guid.NewGuid().ToString();
        var opened = new List<string>();
        Assert.IsTrue(SingleInstance.Start(settings, [], Dispatcher.CurrentDispatcher, opened.AddRange));
        // Writers send text in blocks, so the end of a block could look like the end of the message.
        var others = Enumerable.Repeat("a", 2048);
        Assert.Throws<ArgumentException>(
            () => SingleInstance.Start(settings, [.. others, "note.md\uD800"], Dispatcher.CurrentDispatcher, opened.AddRange));
        Assert.IsFalse(SingleInstance.Start(settings, ["ö.md", "b.md"], Dispatcher.CurrentDispatcher, opened.AddRange));
        UserInterface.WaitFor(() => opened.Count > 0);
        CollectionAssert.AreEqual(new[] { "ö.md", "b.md" }, opened);
    });

    [TestMethod]
    public void AnErrorWhileClosingKeepsTheWindow() => WithWindow((window, folder) =>
    {
        window.Editor.Document.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        var isFailing = true;
        window.DocumentNotice.IsVisibleChanged += (_, _) =>
        {
            if (isFailing)
            {
                throw new NotImplementedException();
            }
        };
        window.Close();
        isFailing = false;
        Assert.IsTrue(window.IsVisible);
        Assert.IsTrue(window.AppNotice.IsVisible);
        Assert.AreEqual("mine original", window.Editor.Text);
        folder.Write("note.md", "mine original");
    });

    /// <summary>A second start of the app can ask for another note at any moment.</summary>
    [TestMethod]
    public void AnAnswerIsAboutTheNoteThatWasAskedAbout() => WithWindow((window, folder) =>
    {
        var (second, third) = (folder.Write("second.md", "second"), folder.Write("third.md", "third"));
        window.Editor.Document.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            window.OpenPaths([third]);
            Assert.AreEqual("mine original", window.Editor.Text);
            Press(Application.Current.Windows.OfType<Dialog>().Single(), "Save as a Copy");
        });
        window.OpenPaths([second]);
        Assert.AreEqual("mine original", File.ReadAllText(Path.Combine(folder.Location, "note (my version).md")));
        UserInterface.WaitFor(() => window.Title == "third.md");
    });

    [TestMethod]
    public void AProjectFolderCanBeReplaced() => WithWindow((window, folder) =>
    {
        var project = Path.Combine(folder.Location, "project");
        var note = folder.Write(@"project\x.md", "one");
        window.OpenPaths([project, note]);
        Directory.Move(project, project + " old");
        folder.Write(@"project\x.md", "two");
        window.Sidebar.Refresh();
        Assert.AreEqual("two", window.Editor.Text);
        folder.Write(@"project\x.md", "three");
        UserInterface.WaitFor(() => window.Editor.Text == "three");
    });

    [TestMethod]
    public void ANameThatWindowsWouldChangeIsRefused() => WithWindow((window, folder) =>
    {
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Answer("OK");
            var dialog = Application.Current.Windows.OfType<Dialog>().Single();
            dialog.NameBox.Text = "new.md.";
            Press(dialog, "Rename");
        });
        window.Sidebar.Rename(new FolderNode(Path.Combine(folder.Location, "note.md"), isFolder: false, isProject: false));
        Assert.IsTrue(File.Exists(Path.Combine(folder.Location, "note.md")));
        Assert.AreEqual("note.md", window.Title);
    });

    [TestMethod]
    public void WarningsStayUntilTheyAreDismissed() => WithWindow((window, folder) =>
    {
        window.Warn("first");
        window.Warn("second");
        window.Warn("first");
        window.OpenPaths([folder.Write("other.md", "other")]);
        Assert.AreEqual("first\nsecond", Descendants(window.AppNotice).OfType<TextBlock>().First(text => text.Text.Contains("first")).Text);
        Press(window.AppNotice, "Dismiss");
        Assert.IsFalse(window.AppNotice.IsVisible);
        window.Warn("third");
        Assert.IsTrue(Descendants(window.AppNotice).OfType<TextBlock>().Any(text => text.Text == "third"));
    });

    [TestMethod]
    public void TheSidebarAndSettingsFollowACopy() => WithWindow((window, folder) =>
    {
        window.Editor.Document.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        UserInterface.WaitFor(() => window.DocumentNotice.IsVisible);
        Press(window.DocumentNotice, "Save as a Copy");
        var copy = Path.Combine(folder.Location, "note (my version).md");
        Assert.IsFalse(window.DocumentNotice.IsVisible);
        Assert.AreEqual(copy, window.Sidebar.Current);
        Assert.AreEqual(copy, new SettingsStore(Path.Combine(folder.Location, ".settings", "settings.json")).Current.LastFile);
        Assert.AreEqual("mine original", File.ReadAllText(copy));
        Assert.AreEqual("theirs", File.ReadAllText(Path.Combine(folder.Location, "note.md")));
        UserInterface.WaitFor(() => (window.Sidebar.Tree.SelectedItem as FolderNode)?.Path == copy);
    });

    [TestMethod]
    public void AChangeByAnotherProgramShowsByItself() => WithWindow((window, folder) =>
    {
        folder.Write("note.md", "original and more");
        UserInterface.WaitFor(() => window.Editor.Text == "original and more");
        Assert.AreEqual("note.md", window.Title);
    });

    [TestMethod]
    public void ADeletedNoteStaysOnScreen() => WithWindow((window, folder) =>
    {
        var path = Path.Combine(folder.Location, "note.md");
        File.Delete(path);
        UserInterface.WaitFor(() => window.DocumentNotice.IsVisible);
        Assert.AreEqual("original", window.Editor.Text);
        Press(window.DocumentNotice, "Save It Again");
        Assert.AreEqual("original", File.ReadAllText(path));
        Assert.IsFalse(window.DocumentNotice.IsVisible);
    });

    [TestMethod]
    public void NewNotesGetAFreeName() => WithWindow((window, folder) =>
    {
        window.Sidebar.NewNote();
        Assert.AreEqual("Untitled.md", window.Title);
        window.Sidebar.NewNote();
        Assert.AreEqual("Untitled 2.md", window.Title);
        Assert.IsTrue(File.Exists(Path.Combine(folder.Location, "Untitled 2.md")));
    });

    [TestMethod]
    public void TextThatIsNotSavedIsNotLeftWithoutAsking() => WithWindow((window, folder) =>
    {
        var other = folder.Write("other.md", "other");
        window.Editor.Document.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        Answer("Go Back");
        window.OpenPaths([other]);
        Assert.AreEqual("mine original", window.Editor.Text);
        Answer("Save as a Copy");
        window.OpenPaths([other]);
        Assert.AreEqual("other", window.Editor.Text);
        Assert.AreEqual("mine original", File.ReadAllText(Path.Combine(folder.Location, "note (my version).md")));
        Assert.AreEqual("theirs", File.ReadAllText(Path.Combine(folder.Location, "note.md")));
    });

    [TestMethod]
    public void DeletingAFolderKeepsTextThatIsNotSaved() => WithWindow((window, folder) =>
    {
        var path = folder.Write(@"sub\deep\x.md", "original");
        window.OpenPaths([path]);
        window.Editor.Document.Insert(0, "mine ");
        folder.Write(@"sub\deep\x.md", "theirs");
        var sub = new FolderNode(Path.Combine(folder.Location, "sub"), isFolder: true, isProject: false);

        Answer("Move to Recycle Bin", "Go Back");
        window.Sidebar.Delete(sub);
        Assert.IsTrue(File.Exists(path));

        Answer("Move to Recycle Bin", "Save as a Copy");
        window.Sidebar.Delete(sub);
        Assert.IsFalse(Directory.Exists(sub.Path));
        var copy = Path.Combine(folder.Location, "x (my version).md");
        Assert.AreEqual("mine original", File.ReadAllText(copy));
        Assert.AreEqual(copy, window.Sidebar.Current);
    });

    [TestMethod]
    public void DeletingTheOpenNoteClosesIt() => WithWindow((window, folder) =>
    {
        Answer("Move to Recycle Bin");
        window.Sidebar.Delete(new FolderNode(Path.Combine(folder.Location, "note.md"), isFolder: false, isProject: false));
        Assert.IsFalse(window.Editor.IsVisible);
        Assert.IsTrue(window.Welcome.IsVisible);
        Assert.AreEqual("EddaMarkdown", window.Title);
        Assert.IsEmpty(Directory.GetFiles(folder.Location));
    });

    [TestMethod]
    public void TheOpenNoteFollowsARename() => WithWindow((window, folder) =>
    {
        window.OpenPaths([folder.Write(@"sub\x.md", "original")]);
        window.Editor.Document.Insert(0, "mine ");
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            var dialog = Application.Current.Windows.OfType<Dialog>().Single();
            dialog.NameBox.Text = "renamed";
            Press(dialog, "Rename");
        });
        window.Sidebar.Rename(new FolderNode(Path.Combine(folder.Location, "sub"), isFolder: true, isProject: false));
        UserInterface.WaitFor(() => window.Title == "x.md");
        Assert.AreEqual("mine original", File.ReadAllText(Path.Combine(folder.Location, @"renamed\x.md")));
        Assert.IsFalse(window.DocumentNotice.IsVisible);
    });

    [TestMethod]
    public void TheThemeSwitchesWhileTheWindowIsOpen() => WithWindow((window, _) =>
    {
        App.Theme.Choice = ThemeChoice.Dark;
        Assert.AreEqual(Palette.Dark.Background, window.Background);
        Assert.AreEqual(Palette.Dark.Background, window.Editor.Background);
        App.Theme.Choice = ThemeChoice.Light;
        Assert.AreEqual(Palette.Light.Background, window.Background);
        Assert.AreEqual(Palette.Light.Text, window.Editor.Foreground);
    });

    /// <summary>Set EDDA_SNAPSHOTS to a folder to write pictures of the windows there.</summary>
    [TestMethod]
    public void Snapshots()
    {
        if (Environment.GetEnvironmentVariable("EDDA_SNAPSHOTS") is not { } pictures)
        {
            return;
        }
        WithWindow((window, folder) =>
        {
            foreach (var name in new[] { "Garden/Plants.md", "Garden/Tools/Mower.md", "Recipes/Soup.md", "To do.md", "Ideas.txt" })
            {
                folder.Write(name, "");
            }
            var note = folder.Write("Garden/Cat weights.md", Sample.Text);
            UserInterface.WaitFor(() => window.Sidebar.Tree.Items.Cast<FolderNode>().Single().Children.Count == 5);
            window.Sidebar.Tree.Items.Cast<FolderNode>().Single().Children[0].IsExpanded = true;
            window.OpenPaths([note]);
            foreach (var theme in new[] { ThemeChoice.Dark, ThemeChoice.Light })
            {
                App.Theme.Choice = theme;
                var ending = $"{theme}.png".ToLowerInvariant();
                window.Warn("This is what a message looks like.");
                Save(window, $"window-{ending}");
                var settings = new SettingsWindow(window, new SettingsStore(Path.Combine(folder.Location, ".settings", "settings.json")), Updates.ForThisApp(), () => { });
                settings.Show();
                Save(settings, $"settings-{ending}");
                settings.Close();
                var report = new ReportWindow(window, new IssueReporter(new HttpClientHandler()));
                report.Show();
                report.ReportBox.Text = "The table in “Cat weights” is cut off.\nIt was fine before I made the window smaller.";
                Save(report, $"report-{ending}");
                report.Close();
                var quickOpen = new QuickOpen(window, [folder.Location], _ => { }, _ => { });
                quickOpen.Show();
                UserInterface.WaitFor(() => quickOpen.Results.Items.Count > 0);
                Save(quickOpen, $"quick-open-{ending}");
                quickOpen.Close();
            }
        });

        void Save(Window window, string name)
        {
            window.UpdateLayout();
            UserInterface.Settle();
            EditorTests.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), Path.Combine(pictures, name));
        }
    }

    private static void WithWindow(Action<MainWindow, TemporaryFolder> action) => UserInterface.Run(() =>
    {
        using var folder = new TemporaryFolder("Notes");
        var note = folder.Write("note.md", "original");
        var store = new SettingsStore(Path.Combine(folder.Location, ".settings", "settings.json"));
        store.Update(settings =>
        {
            settings.Folders.Add(folder.Location);
            settings.LastFile = note;
        });
        var window = new MainWindow(store, Updates.ForThisApp()) { ShowActivated = false };
        window.Show();
        try
        {
            action(window, folder);
            Assert.IsTrue(window.CanEndSession());
        }
        finally
        {
            if (!window.CanEndSession())
            {
                // The test failed already, and a question would hide why.
                Answer("Discard Changes");
            }
            window.Close();
        }
    });

    /// <summary>Presses these buttons in the dialogs that open next.</summary>
    private static void Answer(params string[] titles)
    {
        if (titles.Length > 0)
        {
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                Answer([.. titles.Skip(1)]);
                Press(Application.Current.Windows.OfType<Dialog>().Single(), titles[0]);
            });
        }
    }

    private static void Press(DependencyObject parent, string title) =>
        Descendants(parent).OfType<Button>().Single(button => (string)button.Content == title)
            .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent))
            .Select(index => VisualTreeHelper.GetChild(parent, index))
            .SelectMany(child => Descendants(child).Prepend(child));
}
