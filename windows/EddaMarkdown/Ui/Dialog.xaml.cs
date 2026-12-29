using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace EddaMarkdown.Ui;

/// <summary>A question to the user. Message boxes of Windows have no dark mode.</summary>
internal sealed partial class Dialog : Window
{
    private int answer = -1;

    private Dialog(Window owner, string message, string detail, string[] buttons)
    {
        InitializeComponent();
        App.Theme.Follow(this);
        Owner = owner;
        Message.Text = message;
        Detail.Text = detail;
        Detail.Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        NameBox.Visibility = Visibility.Collapsed;
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var button = new Button
            {
                Content = buttons[i],
                IsDefault = i == 0,
                IsCancel = i == buttons.Length - 1,
                Margin = new Thickness(8, 0, 0, 0),
            };
            button.Click += (_, _) =>
            {
                answer = index;
                DialogResult = true;
            };
            Buttons.Children.Add(button);
        }
    }

    /// <summary>
    /// Returns the index of the button that was pressed, or -1. Enter presses the first one and Escape the last one.
    /// </summary>
    public static int Ask(Window owner, string message, string detail, params string[] buttons)
    {
        var dialog = new Dialog(owner, message, detail, buttons);
        dialog.ShowDialog();
        return dialog.answer;
    }

    /// <summary>Returns the new name, or null when the user cancels or enters nothing.</summary>
    public static string? AskForName(Window owner, string message, string name, string button)
    {
        var dialog = new Dialog(owner, message, "", [button, "Cancel"]);
        dialog.NameBox.Visibility = Visibility.Visible;
        dialog.NameBox.Text = name;
        dialog.NameBox.Select(0, Path.GetFileNameWithoutExtension(name).Length);
        dialog.NameBox.Focus();
        dialog.ShowDialog();
        var entered = dialog.NameBox.Text.Trim();
        return dialog.answer == 0 && entered.Length > 0 ? entered : null;
    }
}
