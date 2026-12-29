using System.IO;
using System.Text.RegularExpressions;

namespace EddaMarkdown.Files;

/// <summary>Brings paths from links, settings and other programs into the form that the app compares.</summary>
internal static class LocalPath
{
    private static readonly Regex Scheme = new(@"^[a-z][a-z0-9+.\-]+:", RegexOptions.IgnoreCase);

    /// <summary>The path with single backslashes, and with none at the end unless it is a drive.</summary>
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Length > Path.GetPathRoot(full).Length ? full.TrimEnd('\\') : full;
    }

    /// <summary>
    /// Returns the path that a destination points to, or null when it is not on a local path. A network
    /// address counts as remote, because only looking at it already sends the user's credentials there.
    /// </summary>
    public static string? Resolve(string documentPath, string destination)
    {
        var target = Uri.UnescapeDataString(destination.Split('#')[0]).Replace('/', '\\');
        if (target.Length == 0 || target.StartsWith(@"\\", StringComparison.Ordinal) || Scheme.IsMatch(destination))
        {
            return null;
        }
        try
        {
            var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(documentPath)!, target));
            // Names such as “con” become a device path.
            var leavesDisk = IsNetworkOrDevice(path) && !IsNetworkOrDevice(documentPath);
            return leavesDisk ? null : path;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // The destination has characters that no Windows path can have.
            return null;
        }
    }

    private static bool IsNetworkOrDevice(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);
}
