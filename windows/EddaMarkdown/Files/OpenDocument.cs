using System.IO;
using EddaMarkdown.Core;
using ICSharpCode.AvalonEdit.Document;

namespace EddaMarkdown.Files;

/// <summary>Something that only the user can decide. Until then, the file is not touched.</summary>
internal enum Decision
{
    /// <summary>Another program changed the file while there were unsaved edits.</summary>
    Conflict,

    /// <summary>Another program deleted or moved the file.</summary>
    Missing,
}

/// <summary>
/// The open file and its text. Only the user's edits are ever saved, and never over a version of
/// the file that this object has not seen.
/// </summary>
internal sealed class OpenDocument
{
    /// <summary>
    /// The version of the file that the text is based on, which saving may replace. There is none from a
    /// conflict until its end, so that nothing but an answer can replace anything.
    /// </summary>
    private ulong? known;

    /// <summary>In a conflict, the other version that the user was told about. Later ones do not replace it.</summary>
    private ulong otherStamp;

    /// <summary>Whether the conflict was found while carrying out the user's answer to another one.</summary>
    private bool isRenewed;

    private bool bom;

    /// <summary>The version of the text that the file had, or null when the user wants this text in any case.</summary>
    private ITextSourceVersion? savedVersion;

    public OpenDocument(string path)
    {
        var file = EddaCore.Read(path);
        Location = path;
        Text = new TextDocument(file.Text);
        (known, bom, savedVersion) = (file.Stamp, file.Bom, Text.Version);
    }

    /// <summary>A save, a look at the disk or a decision of the user is done, whatever came out of it.</summary>
    public event Action? StateChanged;

    /// <summary>A message that the user must not miss, whatever happens to the document: where another program's version is.</summary>
    public event Action<string>? Rescued;

    public string Location { get; private set; }

    public string Name => Path.GetFileName(Location);

    public TextDocument Text { get; }

    /// <summary>Stays until the user answers or nothing is left to decide, whatever fails meanwhile.</summary>
    public Decision? Question { get; private set; }

    /// <summary>Why the file could not be read the last time.</summary>
    public string? ReadFailure { get; private set; }

    /// <summary>Why the text could not be saved. Being able to read the file does not change that.</summary>
    public string? SaveFailure { get; private set; }

    /// <summary>What is wrong with the document, for the user.</summary>
    public string? Problem
    {
        get
        {
            var question = Question switch
            {
                null => null,
                Decision.Missing => "This file was moved or deleted by another program. The text here is the last version.",
                _ when isRenewed => "Another program changed this file again in the meantime, so nothing happened yet. Your version is not saved.",
                _ => "Another program changed this file while you were editing it. Your version is not saved.",
            };
            string?[] parts =
            [
                question,
                ReadFailure is null ? null : $"This file could not be read. {ReadFailure}",
                SaveFailure is null ? null : $"Your version could not be saved. {SaveFailure}",
            ];
            return parts.Any(part => part is not null) ? string.Join(" ", parts.Where(part => part is not null)) : null;
        }
    }

    /// <summary>
    /// Whether the file is known to hold this text, so that closing the document loses nothing. A file that
    /// cannot be read may be gone.
    /// </summary>
    public bool IsSaved => !IsEdited && Question != Decision.Missing && ReadFailure is null;

    /// <summary>Whether <see cref="Save"/> would write, instead of waiting for edits or for the user.</summary>
    public bool CanSave => IsEdited && Question is null;

    private bool IsEdited => !ReferenceEquals(Text.Version, savedVersion);

    /// <summary>Saves unsaved edits, unless the user has to decide something first.</summary>
    public void Save() => Do(() =>
    {
        if (!CanSave)
        {
            // The file may be gone or back since the last look.
            TryReading(() => Compare(isAnswer: false));
        }
        if (CanSave)
        {
            TrySaving(() => Write(known));
        }
    });

    /// <summary>Looks whether another program changed the file, and loads the new version if that is safe.</summary>
    public void CheckDisk() => Do(() => TryReading(() => Compare(isAnswer: false)));

    /// <summary>
    /// Replaces the version that the user was told about, or creates the file again if it is gone. If yet
    /// another version turned up since then, nothing happens and the user has to decide again.
    /// </summary>
    public void KeepMine()
    {
        // Also without edits, this text is what the user wants now.
        savedVersion = null;
        ulong? replaced = Question == Decision.Missing ? null : otherStamp;
        Do(() => TrySaving(() => Write(replaced)));
    }

    /// <summary>Replaces this text with the version that the user was told about, unless there is another one by now.</summary>
    public void LoadTheirs() => Do(() => TryReading(() =>
    {
        var file = EddaCore.Read(Location);
        if (file.Stamp == otherStamp)
        {
            Load(file);
        }
        else
        {
            AskAbout(file.Stamp, isAnswer: true);
        }
    }));

    /// <summary>Saves this text as a new file in a folder, and continues in that file.</summary>
    public void SaveCopy(string folder)
    {
        // Also without edits, this text is what the user wants to keep, even if copying fails.
        savedVersion = null;
        Do(() => TrySaving(() =>
        {
            var copy = FreePath(Path.Combine(folder, Name), " (my version)");
            WriteTo(copy, expected: null);
            Location = copy;
        }));
    }

    /// <summary>Follows the text to another file.</summary>
    public void MovedTo(string location)
    {
        Location = location;
        StateChanged?.Invoke();
    }

    /// <summary>A path next to this one that does not exist, with a suffix and if necessary a number.</summary>
    public static string FreePath(string path, string suffix = "")
    {
        var stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + suffix);
        var candidate = stem + Path.GetExtension(path);
        for (var number = 2; Shell.Exists(candidate); number++)
        {
            candidate = $"{stem} {number}{Path.GetExtension(path)}";
        }
        return candidate;
    }

    /// <summary>Tells about the result of a whole operation, but not about what it goes through.</summary>
    private void Do(Action action)
    {
        try
        {
            action();
        }
        finally
        {
            StateChanged?.Invoke();
        }
    }

    private void TryReading(Action action)
    {
        try
        {
            action();
        }
        catch (EddaFileException error)
        {
            ReadFailure = error.Message;
        }
    }

    private void TrySaving(Action action)
    {
        try
        {
            action();
        }
        catch (EddaFileException error)
        {
            SaveFailure = error.Message;
        }
    }

    private void Write(ulong? expected)
    {
        try
        {
            WriteTo(Location, expected);
        }
        catch (EddaFileException error) when (error.Status is FileStatus.Changed or FileStatus.Rescued)
        {
            var isRescue = error.Status == FileStatus.Rescued;
            TryReading(() => Compare(isAnswer: isRescue || Question is not null));
            if (isRescue)
            {
                Rescued?.Invoke(error.Message);
            }
        }
        catch (EddaFileException error) when (error.Status == FileStatus.Missing && Question != Decision.Missing)
        {
            Settle(Decision.Missing);
        }
    }

    /// <summary>What went wrong before does not matter in a new situation.</summary>
    private void Settle(Decision? question) => (Question, ReadFailure, SaveFailure) = (question, null, null);

    private void WriteTo(string path, ulong? expected)
    {
        known = EddaCore.Write(path, Text.Text, bom, expected);
        savedVersion = Text.Version;
        Settle(null);
    }

    /// <param name="isAnswer">Whether the user answered, but about a version that is not there any more.</param>
    private void Compare(bool isAnswer)
    {
        FileContent file;
        try
        {
            file = EddaCore.Read(Location);
        }
        catch (EddaFileException error) when (error.Status == FileStatus.Missing)
        {
            if (Question is null || isAnswer)
            {
                Settle(Decision.Missing);
            }
            return;
        }
        ReadFailure = null;
        // In a file that was written here, what reads as a byte order mark can be a U+FEFF in the text.
        var isSameText = file.Text == Text.Text && (file.Stamp != known || file.Bom == bom);
        if (!IsEdited && file.Stamp == known)
        {
            Settle(null);
        }
        else if (!IsEdited || isSameText)
        {
            Load(file);
        }
        else if (Question == Decision.Conflict && !isAnswer)
        {
            // Stays about the version that the user is being asked about, whatever is on disk now.
        }
        else if (file.Stamp == known)
        {
            // Saving can go on. If it failed, that stays on screen until it works.
            if (Question == Decision.Missing)
            {
                Settle(null);
            }
        }
        else
        {
            AskAbout(file.Stamp, isAnswer);
        }
    }

    private void AskAbout(ulong other, bool isAnswer)
    {
        (known, otherStamp, isRenewed) = (null, other, isAnswer);
        Settle(Decision.Conflict);
    }

    /// <summary>Replaces only the part that differs, so the caret and the scroll position stay.</summary>
    private void Load(FileContent file)
    {
        if (file.Text != Text.Text)
        {
            // If this goes wrong halfway, the text is neither version, and only the user can say what to do with it.
            AskAbout(file.Stamp, isAnswer: false);
            var (start, length, text) = Difference(Text.Text, file.Text);
            try
            {
                Text.Replace(start, length, text);
            }
            finally
            {
                // Undo must not silently revert what another program wrote.
                Text.UndoStack.ClearAll();
            }
        }
        (known, bom, savedVersion) = (file.Stamp, file.Bom, Text.Version);
        Settle(null);
    }

    private static (int Start, int Length, string Text) Difference(string before, string after)
    {
        var shared = Math.Min(before.Length, after.Length);
        var head = 0;
        while (head < shared && before[head] == after[head])
        {
            head++;
        }
        var tail = 0;
        while (tail < shared - head && before[before.Length - 1 - tail] == after[after.Length - 1 - tail])
        {
            tail++;
        }
        return (head, before.Length - head - tail, after.Substring(head, after.Length - head - tail));
    }
}
