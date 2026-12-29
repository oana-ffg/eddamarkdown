using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using EddaMarkdown.Files;

namespace EddaMarkdown.Ui;

/// <summary>Finds documents by name across all project folders. The list of files goes away with the window.</summary>
internal sealed partial class QuickOpen : Window
{
    private const int ShownResults = 100;

    private readonly Action<string> open;
    private readonly CancellationTokenSource closing = new();
    private IReadOnlyList<QuickOpenEntry> entries = [];

    public QuickOpen(Window owner, IReadOnlyList<string> folders, Action<string> open, Action<string> warn)
    {
        this.open = open;
        InitializeComponent();
        Owner = owner;
        Left = owner.Left + (owner.ActualWidth - Width) / 2;
        Top = owner.Top + 80;
        if (owner.WindowState == WindowState.Maximized)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        Query.TextChanged += (_, _) => Filter();
        Query.PreviewKeyDown += OnQueryKeyDown;
        Query.Focus();
        Scan([.. folders], warn);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!closing.IsCancellationRequested)
        {
            Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        closing.Cancel();
    }

    private async void Scan(string[] folders, Action<string> warn)
    {
        Status.Text = "Searching…";
        var unreadable = new List<string>();
        try
        {
            entries = await Task.Run(() => QuickOpenEntry.Find(folders, unreadable, closing.Token));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Status.Text = "";
        Filter();
        if (unreadable.Count > 0)
        {
            warn($"Notes in these folders cannot be found, because the folders cannot be read: {string.Join(", ", unreadable)}");
        }
    }

    private void Filter()
    {
        Results.ItemsSource = QuickOpenEntry.Filter(entries, Query.Text).Take(ShownResults).ToList();
        Results.SelectedIndex = 0;
    }

    private void OnQueryKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                Select(Results.SelectedIndex + 1);
                break;
            case Key.Up:
                Select(Results.SelectedIndex - 1);
                break;
            case Key.Enter:
                OpenSelected();
                break;
            case Key.Escape:
                Close();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Select(int index)
    {
        if (index >= 0 && index < Results.Items.Count)
        {
            Results.SelectedIndex = index;
            Results.ScrollIntoView(Results.SelectedItem);
        }
    }

    private void OnResultClicked(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is QuickOpenEntry)
        {
            OpenSelected();
        }
    }

    private void OpenSelected()
    {
        if (Results.SelectedItem is QuickOpenEntry entry)
        {
            Close();
            open(entry.File);
        }
    }
}
