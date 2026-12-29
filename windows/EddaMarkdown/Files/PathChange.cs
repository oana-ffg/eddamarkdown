namespace EddaMarkdown.Files;

/// <summary>What a change to a file or folder means for the paths below it.</summary>
internal static class PathChange
{
    /// <summary>Whether a path is this file or folder, or lies below it.</summary>
    public static bool IsWithin(string? path, string container) =>
        path is not null
        && path.StartsWith(container, StringComparison.OrdinalIgnoreCase)
        && (path.Length == container.Length || path[container.Length] == '\\' || container.EndsWith("\\", StringComparison.Ordinal));

    /// <summary>Where a path is after the file or folder around it got another path.</summary>
    public static string Follow(string path, string from, string to) => to + path.Substring(from.Length);
}
