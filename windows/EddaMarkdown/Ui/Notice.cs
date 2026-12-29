using System.Windows;
using System.Windows.Controls;

namespace EddaMarkdown.Ui;

/// <summary>A message above the document that stays until it is dealt with.</summary>
internal sealed class Notice : Border
{
    private readonly TextBlock text = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal };

    public Notice()
    {
        var row = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(text);
        Child = row;
        Padding = new Thickness(16, 8, 16, 8);
        Visibility = Visibility.Collapsed;
        SetResourceReference(BackgroundProperty, nameof(Palette.Notice));
    }

    public void Show(string message, params (string Title, Action Action)[] actions)
    {
        text.Text = message;
        buttons.Children.Clear();
        foreach (var (title, action) in actions)
        {
            var button = new Button { Content = title, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            button.Click += (_, _) => action();
            buttons.Children.Add(button);
        }
        Visibility = Visibility.Visible;
    }

    public void Hide() => Visibility = Visibility.Collapsed;
}
