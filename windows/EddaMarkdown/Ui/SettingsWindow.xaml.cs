using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EddaMarkdown.Files;
using EddaMarkdown.Online;

namespace EddaMarkdown.Ui;

/// <summary>Edits the settings. Every change applies at once.</summary>
internal sealed partial class SettingsWindow : Window
{
    private readonly SettingsStore settings;
    private readonly Updates updates;

    public SettingsWindow(Window owner, SettingsStore settings, Updates updates, Action addFolders)
    {
        (this.settings, this.updates) = (settings, updates);
        InitializeComponent();
        App.Theme.Follow(this);
        Owner = owner;
        foreach (var theme in new[] { ThemeChoice.System, ThemeChoice.Dark, ThemeChoice.Light })
        {
            var choice = new RadioButton
            {
                Content = theme.ToString(),
                IsChecked = settings.Current.Theme == theme,
                Margin = new Thickness(0, 0, 20, 0),
            };
            choice.Checked += (_, _) => settings.Update(values => values.Theme = theme);
            Themes.Children.Add(choice);
        }
        ReopenBox.IsChecked = settings.Current.ReopenLast;
        ReopenBox.Click += (_, _) => settings.Update(values => values.ReopenLast = ReopenBox.IsChecked == true);
        UpdatesBox.IsChecked = settings.Current.AutomaticUpdates;
        UpdatesBox.Click += (_, _) => settings.Update(values => values.AutomaticUpdates = UpdatesBox.IsChecked == true);
        UpdatesBox.IsEnabled = Updates.IsInstalled;
        UpdateButton.IsEnabled = Updates.IsInstalled;
        UpdateButton.Click += async (_, _) => await updates.Check();
        ReportButton.Click += (_, _) => new ReportWindow(this, new IssueReporter(new HttpClientHandler())).ShowDialog();
        AddButton.Click += (_, _) => addFolders();
        RemoveButton.Click += (_, _) => settings.Update(values => values.Folders.RemoveAt(Folders.SelectedIndex));
        UpButton.Click += (_, _) => Move(-1);
        DownButton.Click += (_, _) => Move(1);
        SmallerButton.Click += (_, _) => settings.Update(values => values.FontSize--);
        LargerButton.Click += (_, _) => settings.Update(values => values.FontSize++);
        Folders.SelectionChanged += (_, _) => UpdateButtons();
        PreviewKeyDown += OnEscape;
        settings.Changed += Refresh;
        updates.Changed += ShowUpdate;
        Closed += (_, _) =>
        {
            settings.Changed -= Refresh;
            updates.Changed -= ShowUpdate;
        };
        Refresh();
        ShowUpdate();
    }

    private void ShowUpdate()
    {
        var status = Updates.IsInstalled ? updates.Status : "This copy was not installed, so it does not update itself.";
        UpdateText.Text = $"EddaMarkdown {updates.Current}. {status}";
    }

    private void Refresh()
    {
        var selected = Folders.SelectedIndex;
        Folders.ItemsSource = settings.Current.Folders.ToList();
        Folders.SelectedIndex = Math.Min(selected, Folders.Items.Count - 1);
        FontSizeText.Text = $"{settings.Current.FontSize:0.#}";
        SmallerButton.IsEnabled = settings.Current.FontSize > Settings.SmallestFont;
        LargerButton.IsEnabled = settings.Current.FontSize < Settings.LargestFont;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        RemoveButton.IsEnabled = Folders.SelectedIndex >= 0;
        UpButton.IsEnabled = Folders.SelectedIndex > 0;
        DownButton.IsEnabled = Folders.SelectedIndex >= 0 && Folders.SelectedIndex < Folders.Items.Count - 1;
    }

    private void Move(int step)
    {
        var (from, to) = (Folders.SelectedIndex, Folders.SelectedIndex + step);
        settings.Update(values => (values.Folders[from], values.Folders[to]) = (values.Folders[to], values.Folders[from]));
        Folders.SelectedIndex = to;
    }

    private void OnEscape(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }
}
