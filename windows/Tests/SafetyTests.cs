using System.IO;
using System.Text;
using EddaMarkdown.Files;

namespace EddaMarkdown.Tests;

/// <summary>
/// Random edits, outside changes, failures and answers in any order. Whatever happens, no version of a file
/// is overwritten unless the user knew it, and no text disappears unless the user let it go.
/// </summary>
[TestClass]
public sealed class SafetyTests : IDisposable
{
    /// <summary>A byte order mark at the start of a file. In a text, this can be a character, too.</summary>
    private const string Mark = "\uFEFF";

    private static readonly string[] Contents = ["base", Mark + "base", "A" + Mark + "base"];
    private readonly List<string> history = [];
    private readonly HashSet<string> seen = [];
    private TemporaryFolder folder = null!;
    private OpenDocument document = null!;

    /// <summary>Another program has the file open. If it shares it, the app can still read it.</summary>
    private FileStream? holder;

    /// <summary>Whether the text came from a file with a byte order mark. The user cannot see or edit that.</summary>
    private bool hasMark;

    /// <summary>What was last loaded from or saved to the open file.</summary>
    private string known = "";

    /// <summary>The version that the conflict on the screen is about.</summary>
    private string? asked;

    /// <summary>Whether a conflict came up that is not settled. The app is not trusted to remember that.</summary>
    private bool isDisputed;

    /// <summary>Whether the user typed since <see cref="known"/>, or asked to keep the text.</summary>
    private bool isWanted;

    [TestMethod]
    public void NothingIsLostInAnyOrderOfEvents()
    {
        var fixedSeed = Environment.GetEnvironmentVariable("EDDA_SEED");
        var seeds = fixedSeed is null
            ? Enumerable.Range(0, 40).Select(_ => Guid.NewGuid().GetHashCode()).ToList()
            : [int.Parse(fixedSeed)];
        foreach (var seed in seeds)
        {
            var random = new Random(seed);
            Start(Contents[random.Next(Contents.Length)]);
            try
            {
                for (var i = 0; i < 120; i++)
                {
                    Step(random);
                    seen.Add($"{document.Question}, {(document.ReadFailure is null ? "" : "read")}, {(document.SaveFailure is null ? "" : "save")}");
                }
            }
            catch (AssertFailedException error)
            {
                var steps = string.Join("\n", history.Skip(history.Count - 25));
                Assert.Fail($"EDDA_SEED={seed}: {error.Message}\n{steps}".Replace(Mark, "<FEFF>"));
            }
        }
        if (fixedSeed is null)
        {
            string[] states = ["Conflict, , ", "Conflict, read, ", "Conflict, , save", "Missing, , ", ", read, ", ", , save", ", , "];
            Assert.IsEmpty(states.Except(seen), "the steps reach every state");
        }
    }

    public void Dispose()
    {
        holder?.Dispose();
        folder?.Dispose();
    }

    /// <summary>What the file has to hold for this text to be safe.</summary>
    private string Text => (hasMark ? Mark : "") + document.Text.Text;

    private void Start(string content)
    {
        Dispose();
        holder = null;
        folder = new TemporaryFolder();
        history.Clear();
        Open(content);
    }

    private void Open(string content)
    {
        document = new OpenDocument(folder.Write($"note {history.Count}.md", content));
        (known, asked, isDisputed, isWanted) = (content, null, false, false);
        hasMark = content.StartsWith(Mark, StringComparison.Ordinal);
        history.Add($"opened a note with {content}");
    }

    /// <summary>What the file holds, also while the app may not read it.</summary>
    private string? Disk()
    {
        if (holder is null)
        {
            return File.Exists(document.Location) ? Encoding.UTF8.GetString(File.ReadAllBytes(document.Location)) : null;
        }
        var bytes = new byte[holder.Length];
        holder.Position = 0;
        Assert.AreEqual(bytes.Length, holder.Read(bytes, 0, bytes.Length));
        return Encoding.UTF8.GetString(bytes);
    }

    private void Step(Random random)
    {
        switch (random.Next(18))
        {
            case 17 when document.Text.TextLength > 0:
                isWanted = true;
                Check("delete the first character", () => document.Text.Remove(0, 1), isTyping: true);
                break;
            case 0 or 1 or 2:
                isWanted = true;
                Check("type", () => document.Text.Insert(document.Text.TextLength, $"{history.Count} "), isTyping: true);
                break;
            case 3 or 4 or 5 or 6 or 7:
                Interfere(random);
                break;
            case 8 or 9:
                Leave(isOpeningAnother: random.Next(2) == 0);
                break;
            case 10 or 11:
                Check("look at the disk", document.CheckDisk);
                break;
            // The window offers the answers only with a question.
            case 12 or 13 when document.Question is { } question:
                // What matters most is what happens while the user makes up their mind.
                InterfereSometimes(random);
                isWanted = true;
                Check("keep mine", document.KeepMine, mayReplace: asked, mayCreate: question == Decision.Missing, isAnswer: true);
                break;
            case 14 when document.Question == Decision.Conflict:
                InterfereSometimes(random);
                Check("load theirs", document.LoadTheirs, mayLoad: asked, isAnswer: true);
                break;
            case 15 when holder is null && File.Exists(document.Location):
                var renamed = Path.Combine(folder.Location, $"renamed {history.Count}.md");
                File.Move(document.Location, renamed);
                Check("rename", () => document.MovedTo(renamed), isMove: true);
                break;
            case 16:
                Copy(isPossible: random.Next(2) == 0);
                break;
        }
    }

    /// <summary>Closing a note is only fine if the file has its text. Then another one may be opened.</summary>
    private void Leave(bool isOpeningAnother)
    {
        Check("save", document.Save);
        if (!document.IsSaved)
        {
            return;
        }
        Assert.AreEqual(Text, Disk(), "the text would be gone");
        if (isOpeningAnother)
        {
            holder?.Dispose();
            holder = null;
            Open(Contents[history.Count % Contents.Length]);
        }
    }

    private void Copy(bool isPossible)
    {
        isWanted = true;
        var (old, before) = (document.Location, Disk());
        Check("copy", () => document.SaveCopy(isPossible ? folder.Location : Path.Combine(folder.Location, "missing")), isMove: true);
        if (document.Location != old)
        {
            Assert.AreEqual(before, File.Exists(old) ? Encoding.UTF8.GetString(File.ReadAllBytes(old)) : null);
        }
    }

    private void InterfereSometimes(Random random)
    {
        if (random.Next(2) == 0)
        {
            Interfere(random);
        }
    }

    /// <summary>Another program does something. The app does not know about it yet.</summary>
    private void Interfere(Random random)
    {
        if (holder is not null)
        {
            holder.Dispose();
            holder = null;
            history.Add("another program closes the file");
            return;
        }
        var action = random.Next(6);
        if (action < 4)
        {
            var fresh = $"other {history.Count}";
            string[] others = ["base", known, Text, Mark + Text, document.Text.Text, fresh, fresh];
            var bytes = random.Next(6) == 0 ? [0xFF, .. Encoding.UTF8.GetBytes(fresh)] : Encoding.UTF8.GetBytes(others[random.Next(others.Length)]);
            File.WriteAllBytes(document.Location, bytes);
        }
        else if (action == 4)
        {
            File.Delete(document.Location);
        }
        else if (File.Exists(document.Location))
        {
            holder = File.Open(document.Location, FileMode.Open, FileAccess.Read, random.Next(2) == 0 ? FileShare.None : FileShare.Read);
        }
        history.Add($"another program: file {Disk() ?? "none"}{(holder is null ? "" : ", held open")}");
    }

    /// <summary>Lets the app do something and checks what became of the file and the text.</summary>
    private void Check(
        string name, Action action, string? mayReplace = null, bool mayCreate = false, string? mayLoad = null,
        bool isAnswer = false, bool isTyping = false, bool isMove = false)
    {
        var (diskBefore, textBefore, wasWanted) = (Disk(), Text, isWanted);
        var wasConflict = document.Question == Decision.Conflict;
        action();
        if (holder is not null && holder.Name != document.Location)
        {
            // The file that is held open is not the open document any more.
            holder?.Dispose();
            holder = null;
        }
        var diskAfter = Disk();
        if (document.IsSaved && !isTyping && !isMove && (!isWanted || mayLoad is not null)
            && (diskAfter == document.Text.Text || diskAfter == Mark + document.Text.Text))
        {
            // The user wanted nothing else, so this may be another version.
            hasMark = diskAfter == Mark + document.Text.Text;
        }
        var text = Text;
        history.Add($"{name}: file {diskAfter ?? "none"}, text {text}, {document.Question}, {document.ReadFailure}, {document.SaveFailure}");

        if (!isMove && diskBefore != diskAfter)
        {
            Assert.AreEqual(diskAfter, text, "the app only writes the text in the window");
            if (diskBefore is null)
            {
                Assert.IsTrue(mayCreate, "created a deleted file without asking");
            }
            else
            {
                Assert.IsTrue(diskBefore == mayReplace || (diskBefore == known && !isDisputed), "overwrote a version without asking");
            }
        }
        if (text != textBefore && !isTyping)
        {
            Assert.IsTrue(!wasWanted || text == mayLoad, "dropped text for something the user was not asked about");
            Assert.AreEqual(text, diskAfter, "loaded something that is not in the file");
        }
        if (document.IsSaved)
        {
            // Everything in the window is, or was until another program changed it, in the file.
            if (isWanted || isDisputed || text != textBefore)
            {
                Assert.AreEqual(text, diskAfter, "says that unsaved text is safe");
            }
            (known, isWanted, isDisputed) = (text, false, false);
        }
        if (document.Question == Decision.Conflict)
        {
            // A new question is about what is on disk now. So is one that comes back after an answer, unless that failed.
            if (!wasConflict || (isAnswer && document.ReadFailure is null && document.SaveFailure is null))
            {
                asked = diskAfter;
            }
            isDisputed = true;
        }
        else
        {
            asked = null;
        }
        Assert.IsTrue(!isDisputed || document.Question is not null, "forgot to ask");
    }
}
