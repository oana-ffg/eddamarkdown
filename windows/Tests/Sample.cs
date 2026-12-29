namespace EddaMarkdown.Tests;

internal static class Sample
{
    public static readonly string Text = """
        ---
        title: Cat notes
        ---
        # Cat weights 🐈

        Weighed **every Sunday** with the *kitchen* scale, never `by hand`. See [the guide](guide.md) or https://example.com/cats. ~~Old scale~~

        | Cat | Weight | Notes |
        |:----|-------:|:-----:|
        | **Mia** | 4,2 kg | Eats well |
        | Bo | 5,1 kg | On a diet since the last visit, with smaller portions in the evening and more play<br>Next check in `May` |
        | Æsa | | |

        ## To do

        - [x] Buy food
        - [ ] Clean the scale, which is a longer item that should wrap onto the next line and stay lined up with its own text
        - Plain item
          - Nested item
        1. First
        2. Second

        > A quote that is long enough to wrap onto a second line, so the bar beside it has to continue all the way down.
        > > Nested quote

        ```csharp
        var weight = 4.2; // **not bold**
        ```

        ---

        The end.

        """.Replace("\r\n", "\n");

    /// <summary>A document of a bit more than 300 KB, with many tables.</summary>
    public static readonly string Large = string.Concat(Enumerable.Repeat(Text.Substring(Text.IndexOf('#')), 400));
}
