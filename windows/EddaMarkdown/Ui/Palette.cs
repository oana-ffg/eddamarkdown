using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace EddaMarkdown.Ui;

/// <summary>
/// The colors of light or dark mode. The editor uses the properties, and XAML finds them as resources
/// with the same names.
/// </summary>
internal sealed class Palette : ResourceDictionary
{
    public static readonly Palette Dark = new()
    {
        IsDark = true,
        Background = Brush("#1E1E1E"),
        Panel = Brush("#252526"),
        Text = Brush("#DCDCDC"),
        Muted = Brush("#8E8E8E"),
        Accent = Brush("#6CA8F0"),
        Border = Brush("#454545"),
        CodeBackground = Brush("#14FFFFFF"),
        Hover = Brush("#313133"),
        Selected = Brush("#3F3F44"),
        Selection = Brush("#2F5480"),
        Match = Brush("#6B5A1E"),
        Notice = Brush("#4A3A1C"),
        Thumb = Brush("#5A5A5A"),
    };

    public static readonly Palette Light = new()
    {
        Background = Brush("#FFFFFF"),
        Panel = Brush("#F5F5F5"),
        Text = Brush("#1F1F1F"),
        Muted = Brush("#6B6B6B"),
        Accent = Brush("#0A5EBF"),
        Border = Brush("#D0D0D0"),
        CodeBackground = Brush("#0D000000"),
        Hover = Brush("#EAEAEA"),
        Selected = Brush("#D9D9D9"),
        Selection = Brush("#B4D7FF"),
        Match = Brush("#FFE58A"),
        Notice = Brush("#FFF1CC"),
        Thumb = Brush("#B5B5B5"),
    };

    private Palette()
    {
    }

    public bool IsDark { get; private set; }

    public Brush Background { get => Get(); private set => Set(value); }

    public Brush Panel { get => Get(); private set => Set(value); }

    public Brush Text { get => Get(); private set => Set(value); }

    public Brush Muted { get => Get(); private set => Set(value); }

    public Brush Accent { get => Get(); private set => Set(value); }

    public Brush Border { get => Get(); private set => Set(value); }

    public Brush CodeBackground { get => Get(); private set => Set(value); }

    public Brush Hover { get => Get(); private set => Set(value); }

    public Brush Selected { get => Get(); private set => Set(value); }

    /// <summary>Behind selected text.</summary>
    public Brush Selection { get => Get(); private set => Set(value); }

    /// <summary>Behind text that was searched for.</summary>
    public Brush Match { get => Get(); private set => Set(value); }

    public Brush Notice { get => Get(); private set => Set(value); }

    public Brush Thumb { get => Get(); private set => Set(value); }

    private Brush Get([CallerMemberName] string name = "") => (Brush)this[name];

    private void Set(Brush brush, [CallerMemberName] string name = "") => this[name] = brush;

    private static SolidColorBrush Brush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}
