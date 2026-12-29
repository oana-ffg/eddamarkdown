using System.IO;
using System.Text;

namespace EddaMarkdown.Tests;

/// <summary>A folder that is gone after the test.</summary>
internal sealed class TemporaryFolder(string name = "") : IDisposable
{
    private readonly DirectoryInfo root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "EddaMarkdown.Tests", Guid.NewGuid().ToString("N"), name));

    public string Location => root.FullName;

    /// <summary>Writes a file with exactly these characters as UTF-8, and returns its path.</summary>
    public string Write(string name, string text)
    {
        var path = Path.Combine(Location, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text));
        return path;
    }

    public void Dispose() => (name.Length == 0 ? root : root.Parent).Delete(recursive: true);
}
