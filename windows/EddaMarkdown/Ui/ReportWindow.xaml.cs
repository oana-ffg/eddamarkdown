using System.Windows;
using EddaMarkdown.Files;
using EddaMarkdown.Online;

namespace EddaMarkdown.Ui;

/// <summary>Sends a report to the developer. What the user wrote stays here until it has arrived.</summary>
internal sealed partial class ReportWindow : Window
{
    private readonly IssueReporter reporter;
    private readonly CancellationTokenSource closing = new();

    public ReportWindow(Window owner, IssueReporter reporter)
    {
        this.reporter = reporter;
        InitializeComponent();
        App.Theme.Follow(this);
        Owner = owner;
        ReportBox.MaxLength = IssueReporter.LongestMessage;
        Contents.Text = $"The report has this text, the version of EddaMarkdown ({IssueReporter.Version}) and your "
            + $"system ({IssueReporter.System}). It has nothing from your notes.";
        ReportBox.TextChanged += (_, _) => UpdateButtons();
        SendButton.Click += (_, _) => Send();
        GitHubButton.Click += (_, _) => Shell.OpenWebAddress(IssueReporter.Issues);
        Closed += (_, _) => closing.Cancel();
        UpdateButtons();
        Loaded += (_, _) => ReportBox.Focus();
    }

    private void UpdateButtons() => SendButton.IsEnabled = ReportBox.IsEnabled && ReportBox.Text.Trim().Length > 0;

    private async void Send()
    {
        SetEditing(false);
        Status.Text = "Sending…";
        try
        {
            await reporter.Send(ReportBox.Text.Trim(), ReplyBox.Text.Trim(), closing.Token);
            Status.Text = "Your report has arrived. Thank you!";
            CloseButton.Content = "Close";
        }
        catch (IssueReportException error)
        {
            Status.Text = error.Message;
            SetEditing(true);
        }
        catch (OperationCanceledException)
        {
            // The window is closed.
        }
    }

    private void SetEditing(bool isEditing)
    {
        (ReportBox.IsEnabled, ReplyBox.IsEnabled) = (isEditing, isEditing);
        UpdateButtons();
    }
}
