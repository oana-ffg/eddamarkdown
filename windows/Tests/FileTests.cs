using System.IO;
using System.Text;
using EddaMarkdown.Core;
using EddaMarkdown.Files;

namespace EddaMarkdown.Tests;

[TestClass]
public class FileTests
{
    [TestMethod]
    [DataRow("\uFEFF# Title\r\nmixed\nendings\rhere  \r\n\r\n\ttrailing \t")]
    [DataRow("no final line break")]
    [DataRow("")]
    [DataRow("old Mac\rlines\r")]
    [DataRow("combining e\u0301, 🐈 and \u2028 stay\n\n\n")]
    public void OnlyTheTypedTextChanges(string content)
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", content);
        var document = new OpenDocument(path);

        document.Text.Insert(0, "x");
        document.Save();
        Assert.IsTrue(document.IsSaved);
        var bom = content.StartsWith("\uFEFF", StringComparison.Ordinal) ? "\uFEFF" : "";
        AssertBytes(bom + "x" + content.Substring(bom.Length), path);

        document.Text.UndoStack.Undo();
        document.Save();
        AssertBytes(content, path);
    }

    [TestMethod]
    public void StructsReturnedToTheCoreAreFreedCorrectly()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", Sample.Large);
        // A wrong calling convention would free the wrong memory and end the process.
        for (var i = 0; i < 200; i++)
        {
            Assert.AreEqual(Sample.Large.Length, EddaCore.Read(path).Text.Length);
            Assert.IsNotEmpty(EddaCore.Analyze(Sample.Text).OfKind(SpanKind.Heading));
            Assert.ThrowsExactly<EddaFileException>(() => EddaCore.Read(path + ".missing"));
        }
        Assert.IsEmpty(EddaCore.Analyze("").Touching(0, 0));
    }

    [TestMethod]
    public void AFileThatIsNotTextIsRefused()
    {
        using var folder = new TemporaryFolder();
        var path = Path.Combine(folder.Location, "note.md");
        File.WriteAllBytes(path, [0x66, 0xFF, 0xFE, 0x00]);
        var error = Assert.ThrowsExactly<EddaFileException>(() => new OpenDocument(path));
        Assert.AreEqual(FileStatus.NotText, error.Status);
    }

    [TestMethod]
    public void AChangeByAnotherProgramIsLoadedAndTheCaretStays()
    {
        using var folder = new TemporaryFolder();
        var document = new OpenDocument(folder.Write("note.md", "one\ntwo\nthree"));
        var caret = document.Text.CreateAnchor(9);
        folder.Write("note.md", "zero\none\ntwo\nthree");
        document.CheckDisk();
        Assert.AreEqual("zero\none\ntwo\nthree", document.Text.Text);
        Assert.AreEqual(14, caret.Offset);
        Assert.IsTrue(document.IsSaved);
        Assert.IsFalse(document.Text.UndoStack.CanUndo);
    }

    [TestMethod]
    public void AConflictWaitsForTheUser()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        document.Save();
        Assert.AreEqual(Decision.Conflict, document.Question);
        document.Text.Insert(0, "more ");
        document.Save();
        AssertBytes("theirs", path);
        Assert.IsFalse(document.CanSave);
        Assert.IsFalse(document.IsSaved);

        document.KeepMine();
        AssertBytes("more mine original", path);
        Assert.IsTrue(document.IsSaved);
    }

    [TestMethod]
    public void KeepingMineDoesNotReplaceAThirdVersion()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "second");
        document.CheckDisk();
        folder.Write("note.md", "third");
        document.CheckDisk();

        document.KeepMine();
        AssertBytes("third", path);
        Assert.AreEqual(Decision.Conflict, document.Question);
        StringAssert.Contains(document.Problem!, "again");
        document.KeepMine();
        AssertBytes("mine original", path);
        Assert.IsNull(document.Problem);
    }

    [TestMethod]
    public void LoadingTheirsDoesNotLoadAThirdVersion()
    {
        using var folder = new TemporaryFolder();
        var document = new OpenDocument(folder.Write("note.md", "original"));
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "second");
        document.CheckDisk();
        folder.Write("note.md", "third");
        document.LoadTheirs();
        Assert.AreEqual("mine original", document.Text.Text);
        StringAssert.Contains(document.Problem!, "again");
        document.LoadTheirs();
        Assert.AreEqual("third", document.Text.Text);
        Assert.IsTrue(document.IsSaved);
    }

    [TestMethod]
    public void MineIsNotSavedAfterChoosingTheirsWhenTheOriginalComesBack()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        document.CheckDisk();
        folder.Write("note.md", "original");
        document.LoadTheirs();
        StringAssert.Contains(document.Problem!, "again");
        document.CheckDisk();
        Assert.AreEqual(Decision.Conflict, document.Question);
        Assert.IsFalse(document.CanSave);
        document.Save();
        AssertBytes("original", path);
        document.LoadTheirs();
        Assert.AreEqual("original", document.Text.Text);
        Assert.IsTrue(document.IsSaved);
    }

    /// <summary>Whatever fails while the user is being asked, only their answer may end the question.</summary>
    [TestMethod]
    [DataRow("load theirs", false)]
    [DataRow("load theirs", true)]
    [DataRow("keep mine", false)]
    [DataRow("copy", false)]
    [DataRow("copy", true)]
    [DataRow("look", false)]
    [DataRow("look", true)]
    public void FailuresDoNotAnswerAConflict(string action, bool isAway)
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        document.CheckDisk();
        folder.Write("note.md", "original");
        document.LoadTheirs();

        if (isAway)
        {
            File.Move(path, path + ".away");
            Try();
            File.Move(path + ".away", path);
        }
        else
        {
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Try();
                Assert.IsNotNull(document.ReadFailure ?? document.SaveFailure);
            }
        }

        Assert.AreEqual(Decision.Conflict, document.Question);
        document.CheckDisk();
        document.Text.Insert(0, "more ");
        document.Save();
        Assert.IsFalse(document.CanSave);
        Assert.IsFalse(document.IsSaved);
        AssertBytes("original", path);
        document.LoadTheirs();
        Assert.AreEqual("original", document.Text.Text);
        Assert.IsNull(document.Problem);
        Assert.IsTrue(document.IsSaved);

        void Try()
        {
            switch (action)
            {
                case "load theirs":
                    document.LoadTheirs();
                    break;
                case "keep mine":
                    document.KeepMine();
                    break;
                case "copy":
                    document.SaveCopy(Path.Combine(folder.Location, "missing"));
                    break;
                default:
                    document.CheckDisk();
                    break;
            }
        }
    }

    /// <summary>An answer is about the version on the screen. If that one is gone, the old one needs a new answer too.</summary>
    [TestMethod]
    [DataRow("original")]
    [DataRow(null)]
    public void AnAnswerDoesNotCoverTheVersionBeforeIt(string? duringTheAnswer)
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        document.Save();
        if (duringTheAnswer is null)
        {
            File.Delete(path);
        }
        else
        {
            folder.Write("note.md", duringTheAnswer);
        }
        document.KeepMine();
        folder.Write("note.md", "original");
        document.CheckDisk();
        document.Save();
        Assert.AreEqual(Decision.Conflict, document.Question);
        AssertBytes("original", path);
        document.KeepMine();
        AssertBytes("mine original", path);
    }

    /// <summary>Whatever goes wrong while their version loads, it is not replaced without a new answer.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AnErrorWhileLoadingLeavesTheirVersionAlone(bool isBefore)
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        document.CheckDisk();
        EventHandler fail = (_, _) => throw new NotImplementedException();
        if (isBefore)
        {
            document.Text.UpdateStarted += fail;
        }
        else
        {
            document.Text.UpdateFinished += fail;
        }
        // Nothing here cares which error arrives, only that one does.
        Assert.Throws<Exception>(document.LoadTheirs);
        document.Text.UpdateStarted -= fail;
        document.Text.UpdateFinished -= fail;

        Assert.IsFalse(document.CanSave);
        if (!isBefore)
        {
            Assert.IsFalse(document.Text.UndoStack.CanUndo);
        }
        document.Save();
        AssertBytes("theirs", path);
    }

    [TestMethod]
    public void AnotherProgramCanFinishWriting()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        using (var writer = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            document.Save();
            Assert.IsNotNull(document.SaveFailure);
            writer.Write([0x41, 0x42, 0x43], 0, 3);
        }
        AssertBytes("ABCginal", path);
        document.Save();
        Assert.AreEqual(Decision.Conflict, document.Question);
    }

    [TestMethod]
    public void ABrokenNameIsNotTakenForAnother()
    {
        using var folder = new TemporaryFolder();
        var broken = folder.Write("t\uD800.md", "one");
        folder.Write("t\uFFFD.md", "two");
        Assert.ThrowsExactly<EddaFileException>(() => new OpenDocument(broken));
    }

    [TestMethod]
    public void ANoteDeletedAMomentAgoIsNotLeft()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        File.Delete(path);
        document.Save();
        Assert.IsFalse(document.IsSaved);
        Assert.AreEqual(Decision.Missing, document.Question);
    }

    [TestMethod]
    public void AFailedCopyStaysReportedWhileTheFileCanBeRead()
    {
        using var folder = new TemporaryFolder();
        var document = new OpenDocument(folder.Write("note.md", "original"));
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        document.CheckDisk();
        document.SaveCopy(Path.Combine(folder.Location, "missing"));
        document.CheckDisk();
        Assert.IsNotNull(document.SaveFailure);
    }

    [TestMethod]
    public void AnAnswerThatFailsStaysVisibleUntilItWorks()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        document.CheckDisk();
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            document.KeepMine();
        }
        // The attempt itself can change the folder, which makes the app look again.
        document.CheckDisk();
        StringAssert.Contains(document.Problem!, "could not be saved");
        document.KeepMine();
        AssertBytes("mine original", path);
        Assert.IsNull(document.Problem);
    }

    [TestMethod]
    public void SavingADeletedNoteAgainSaysWhyItFailed()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("sub/note.md", "original");
        var document = new OpenDocument(path);
        var sub = Path.GetDirectoryName(path)!;
        Directory.Move(sub, sub + " away");
        document.CheckDisk();
        Assert.IsNull(document.SaveFailure);
        document.KeepMine();
        Assert.IsNotNull(document.SaveFailure);
        Assert.AreEqual(Decision.Missing, document.Question);
        Directory.CreateDirectory(sub);
        document.KeepMine();
        AssertBytes("original", path);
    }

    [TestMethod]
    public void TextOfADeletedFileIsNotReplacedByAnotherFile()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        File.Delete(path);
        document.CheckDisk();
        Assert.IsFalse(document.IsSaved);
        folder.Write("note.md", "another");
        document.KeepMine();
        Assert.AreEqual("original", document.Text.Text);
        Assert.AreEqual(Decision.Conflict, document.Question);
        AssertBytes("another", path);
    }

    [TestMethod]
    public void AFailedCopyLeavesTheTextUnsaved()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        document.Save();
        document.SaveCopy(Path.Combine(folder.Location, "missing"));
        Assert.IsNotNull(document.SaveFailure);
        Assert.IsFalse(document.IsSaved);
        Assert.AreEqual(Decision.Conflict, document.Question);
        Assert.AreEqual(path, document.Location);
    }

    [TestMethod]
    public void ATextThatCouldNotBeCopiedIsNotReplacedByAnotherFile()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        File.Delete(path);
        document.CheckDisk();
        document.SaveCopy(Path.Combine(folder.Location, "missing"));
        Assert.IsNotNull(document.SaveFailure);
        folder.Write("note.md", "another");
        document.CheckDisk();
        Assert.AreEqual("original", document.Text.Text);
        Assert.AreEqual(Decision.Conflict, document.Question);
    }

    [TestMethod]
    public void LoadingTheirsDropsMine()
    {
        using var folder = new TemporaryFolder();
        var document = new OpenDocument(folder.Write("note.md", "original"));
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        document.CheckDisk();
        document.LoadTheirs();
        Assert.AreEqual("theirs", document.Text.Text);
        Assert.IsTrue(document.IsSaved);
    }

    [TestMethod]
    public void ACopyLeavesTheirsAloneAndContinuesInTheCopy()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "\uFEFForiginal");
        folder.Write("note (my version).md", "taken");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        folder.Write("note.md", "theirs");
        document.CheckDisk();
        document.SaveCopy(folder.Location);
        AssertBytes("theirs", path);
        Assert.AreEqual("note (my version) 2.md", document.Name);
        AssertBytes("\uFEFFmine original", document.Location);
        Assert.IsTrue(document.IsSaved);
    }

    [TestMethod]
    public void ADeletedFileComesBackOnlyWhenAsked()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        File.Delete(path);
        document.Text.Insert(0, "mine ");
        document.Save();
        Assert.AreEqual(Decision.Missing, document.Question);
        document.Save();
        Assert.IsFalse(File.Exists(path));
        Assert.IsFalse(document.IsSaved);

        // Someone else's file in its place is not replaced.
        folder.Write("note.md", "another");
        document.KeepMine();
        AssertBytes("another", path);
        Assert.AreEqual(Decision.Conflict, document.Question);

        File.Delete(path);
        document.KeepMine();
        Assert.AreEqual(Decision.Missing, document.Question);
        document.KeepMine();
        AssertBytes("mine original", path);
        Assert.IsTrue(document.IsSaved);
    }

    [TestMethod]
    public void EditsAreSavedAfterAMissingFileComesBack()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        var away = path + ".away";
        File.Move(path, away);
        document.Text.Insert(0, "mine ");
        document.Save();
        File.Move(away, path);
        document.CheckDisk();
        Assert.IsNull(document.Problem);
        Assert.IsTrue(document.CanSave);
        document.Save();
        AssertBytes("mine original", path);
    }

    [TestMethod]
    public void AnUneditedTextFollowsAFileThatIsReplaced()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        // Some programs save by deleting the file first.
        File.Delete(path);
        document.CheckDisk();
        Assert.IsFalse(document.CanSave);
        folder.Write("note.md", "newer version");
        document.CheckDisk();
        Assert.IsNull(document.Problem);
        Assert.AreEqual("newer version", document.Text.Text);
        Assert.IsTrue(document.IsSaved);
    }

    [TestMethod]
    public void ASaveThatIsNoticedOnDiskCanStillBeUndone()
    {
        using var folder = new TemporaryFolder();
        var document = new OpenDocument(folder.Write("note.md", "original"));
        document.Text.Insert(0, "mine ");
        document.Save();
        document.CheckDisk();
        Assert.IsTrue(document.IsSaved);
        document.Text.UndoStack.Undo();
        Assert.AreEqual("original", document.Text.Text);
        Assert.IsTrue(document.CanSave);
    }

    [TestMethod]
    public void TextThatNowStartsLikeAByteOrderMarkCanBeUndone()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "A\uFEFFB");
        var document = new OpenDocument(path);
        document.Text.Remove(0, 1);
        document.Save();
        AssertBytes("\uFEFFB", path);
        document.CheckDisk();
        document.Text.UndoStack.Undo();
        document.Save();
        AssertBytes("A\uFEFFB", path);
    }

    [TestMethod]
    public void DeletingWhatLooksLikeAByteOrderMarkIsAChange()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "A\uFEFFB");
        var document = new OpenDocument(path);
        foreach (var expected in new[] { "\uFEFFB", "B" })
        {
            document.Text.Remove(0, 1);
            document.CheckDisk();
            Assert.IsFalse(document.IsSaved);
            document.Save();
            AssertBytes(expected, path);
        }
    }

    [TestMethod]
    public void AFailedReadIsNotAReasonToSave()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        folder.Write("note.md", "newer version");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            document.CheckDisk();
            Assert.IsNotNull(document.ReadFailure);
            Assert.IsFalse(document.CanSave);
            Assert.IsFalse(document.IsSaved, "the file may be gone");
        }
        document.CheckDisk();
        Assert.IsNull(document.Problem);
        Assert.AreEqual("newer version", document.Text.Text);
    }

    [TestMethod]
    public void AFailedSaveIsTriedAgain()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("note.md", "original");
        var document = new OpenDocument(path);
        document.Text.Insert(0, "mine ");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            document.Save();
            Assert.IsNotNull(document.SaveFailure);
            Assert.IsTrue(document.CanSave);
        }
        document.CheckDisk();
        Assert.IsNotNull(document.Problem, "The message stays until the save succeeds.");
        document.Save();
        Assert.IsNull(document.Problem);
        AssertBytes("mine original", path);
    }

    [TestMethod]
    public void SettingsSurviveARestart()
    {
        using var folder = new TemporaryFolder();
        var path = Path.Combine(folder.Location, "new", "settings.json");
        var store = new SettingsStore(path);
        Assert.AreEqual(15, store.Current.FontSize);
        Assert.IsTrue(store.Current.ReopenLast);
        Assert.IsTrue(store.Current.AutomaticUpdates);
        store.Update(settings =>
        {
            settings.Folders.Add(@"D:\Nøtes 🐈");
            settings.Theme = ThemeChoice.Dark;
            settings.FontSize = 100;
            settings.ReopenLast = false;
            settings.AutomaticUpdates = false;
        });
        store.RememberFile(@"D:\Nøtes 🐈\a.md");

        var settings = new SettingsStore(path).Current;
        CollectionAssert.AreEqual(new[] { @"D:\Nøtes 🐈" }, settings.Folders);
        Assert.AreEqual(ThemeChoice.Dark, settings.Theme);
        Assert.AreEqual(Settings.LargestFont, settings.FontSize);
        Assert.IsFalse(settings.ReopenLast);
        Assert.IsFalse(settings.AutomaticUpdates);
        Assert.AreEqual(@"D:\Nøtes 🐈\a.md", settings.LastFile);
        StringAssert.Contains(File.ReadAllText(path), "\"theme\": \"dark\"");
    }

    [TestMethod]
    public void MissingSettingsKeysHaveDefaults()
    {
        var settings = Settings.Parse("""{ "folders": ["C:/x/../a/", "c:\\A"], "somethingNew": 1 }""");
        Assert.AreEqual(@"C:\a", settings.Folders.Single());
        Assert.AreEqual(ThemeChoice.System, settings.Theme);
        Assert.AreEqual(15, settings.FontSize);
        Assert.IsTrue(settings.ReopenLast);
        Assert.IsTrue(settings.AutomaticUpdates);
    }

    [TestMethod]
    [DataRow("""{ "folders": ["\\\\bad"] }""")]
    [DataRow("""{ "folders": ["not absolute"] }""")]
    [DataRow("""{ "folders": ["C:\\a|b"] }""")]
    [DataRow("{ broken")]
    [DataRow("""{ "theme": "pink" }""")]
    [DataRow("""{ "folders": null }""")]
    [DataRow("""{ "fontSize": "big" }""")]
    public void UnreadableSettingsAreLeftAlone(string content)
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("settings.json", content);
        var store = new SettingsStore(path);
        Assert.IsNotNull(store.Problem);
        store.Update(settings => settings.FontSize = 20);
        Assert.AreEqual(20, store.Current.FontSize);
        AssertBytes(content, path);
    }

    [TestMethod]
    public void SettingsThatCannotBeSavedAreReported()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Write("settings.json", "{}");
        var store = new SettingsStore(path);
        var messages = new List<string>();
        store.Failed += messages.Add;
        folder.Write("settings.json", """{ "fontSize": 12 }""");
        store.Update(settings => settings.FontSize = 20);
        Assert.HasCount(1, messages);
        AssertBytes("""{ "fontSize": 12 }""", path);
    }

    private static void AssertBytes(string expected, string path) =>
        Assert.AreEqual(expected, new UTF8Encoding(false).GetString(File.ReadAllBytes(path)));
}
