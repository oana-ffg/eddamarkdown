namespace EddaMarkdown.Editor;

internal static class ColumnWidths
{
    /// <summary>Shares the available width among columns, so that a table never gets wider than that.</summary>
    /// <param name="smallest">The width of each column's longest word.</param>
    /// <param name="natural">The width of each column without wrapping.</param>
    /// <param name="available">The width for all columns together.</param>
    public static double[] Fit(double[] smallest, double[] natural, double available)
    {
        var (needed, wanted) = (smallest.Sum(), natural.Sum());
        if (wanted <= available)
        {
            return natural;
        }
        if (needed >= available)
        {
            // Words have to break too.
            return [.. smallest.Select(width => width / needed * available)];
        }
        var share = (available - needed) / (wanted - needed);
        return [.. smallest.Zip(natural, (low, high) => low + (high - low) * share)];
    }
}
