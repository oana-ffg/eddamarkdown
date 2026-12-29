using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace EddaMarkdown.Online;

/// <summary>A report did not arrive. The message is for the user.</summary>
internal sealed class IssueReportException(string message) : Exception(message);

/// <summary>
/// Sends what the user wrote to the developer, through a service that turns it into an email. It asks for a
/// small calculation first, which keeps spam away without an account.
/// </summary>
internal sealed class IssueReporter(HttpMessageHandler handler)
{
    public const string Issues = "https://github.com/oana-ffg/eddamarkdown/issues";
    public const int LongestMessage = 4000;
    private const int HardestCalculation = 24;
    private const string Service = "https://issue-intake.firefungames.workers.dev/v1/";

    /// <summary>How long the service recognizes a report that arrives twice.</summary>
    private static readonly TimeSpan Memory = TimeSpan.FromHours(23);

    private readonly HttpClient client = new(handler);
    private readonly Dictionary<(string Message, string ReplyTo), (Guid Id, DateTime Started)> attempts = [];
    private DateTime retryAt;

    /// <summary>For the whole app, because a report that is sent again needs to be recognized.</summary>
    public static IssueReporter Shared { get; } = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    public static string Version { get; } = typeof(IssueReporter).Assembly.GetName().Version.ToString(3);

    public static string System { get; } = RuntimeInformation.OSDescription.Trim();

    /// <summary>Returns when the report has arrived.</summary>
    /// <exception cref="IssueReportException">It has not, as far as anybody knows.</exception>
    /// <exception cref="OperationCanceledException">The user does not want to wait any longer.</exception>
    public async Task Send(string message, string replyTo, CancellationToken cancel)
    {
        if (DateTime.UtcNow < retryAt)
        {
            throw new IssueReportException($"The service needs a pause. {TryAgain()}");
        }
        if (!attempts.TryGetValue((message, replyTo), out var attempt) || DateTime.UtcNow - attempt.Started > Memory)
        {
            // Trying the same report again keeps its number, so that it cannot arrive twice.
            attempts[(message, replyTo)] = attempt = (Guid.NewGuid(), DateTime.UtcNow);
        }
        try
        {
            if (!await TrySend(attempt.Id, message, replyTo, cancel) && !await TrySend(attempt.Id, message, replyTo, cancel))
            {
                throw new IssueReportException("The service did not accept the report. Try again.");
            }
        }
        catch (HttpRequestException error)
        {
            throw new IssueReportException($"There is no connection to the service. {(error.InnerException ?? error).Message}");
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new IssueReportException("The service took too long to answer. Try again.");
        }
        catch (SerializationException)
        {
            throw new IssueReportException("The service gave an answer that this version does not understand.");
        }
    }

    /// <summary>Returns false if the calculation came too late, which a new one can fix.</summary>
    private async Task<bool> TrySend(Guid id, string message, string replyTo, CancellationToken cancel)
    {
        using var question = await client.GetAsync(Service + "challenge", cancel);
        ReadPause(question);
        if (!question.IsSuccessStatusCode)
        {
            throw Refusal(question, await ErrorCode(question));
        }
        var challenge = Json.Read<Challenge>(await question.Content.ReadAsByteArrayAsync());
        if (challenge.Difficulty is < 0 or > HardestCalculation)
        {
            throw new SerializationException("The calculation is not possible.");
        }
        var nonce = await Task.Run(() => Solve(challenge.Token, challenge.Difficulty, cancel), cancel);
        using var body = new ByteArrayContent(Json.Write(new Report
        {
            Id = id.ToString(),
            Token = challenge.Token,
            Nonce = nonce,
            Version = Version,
            System = System,
            Message = message,
            ReplyTo = replyTo.Length == 0 ? null : replyTo,
        }));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var answer = await client.PostAsync(Service + "reports", body, cancel);
        ReadPause(answer);
        if (answer.IsSuccessStatusCode)
        {
            var receipt = Json.Read<Receipt>(await answer.Content.ReadAsByteArrayAsync());
            return receipt.IsAccepted && Guid.TryParse(receipt.Id, out var accepted) && accepted == id
                ? true
                : throw new SerializationException("The receipt is for something else.");
        }
        var code = await ErrorCode(answer);
        return code == "invalid_challenge" ? false : throw Refusal(answer, code);
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage answer) =>
        answer.Content.Headers.ContentType?.MediaType == "application/json"
            ? Json.Read<Problem>(await answer.Content.ReadAsByteArrayAsync()).Error
            : null;

    /// <summary>What to tell the user.</summary>
    private IssueReportException Refusal(HttpResponseMessage answer, string? code) => (answer.StatusCode, code) switch
    {
        (HttpStatusCode.BadRequest, _) => new("The service did not accept the report. Is the email address right?"),
        (_, "duplicate_report") => new("The same report was sent a short time ago, so this one was not sent."),
        (_, "rate_limited") => new($"The service got too many reports. {TryAgain()}"),
        (_, "report_pending") => new($"The service is still delivering this report. {TryAgain()}"),
        _ => new($"The service could not deliver the report. {TryAgain()}"),
    };

    private void ReadPause(HttpResponseMessage answer)
    {
        if (answer.Headers.RetryAfter?.Delta is { } delay)
        {
            retryAt = DateTime.UtcNow + delay;
        }
    }

    private string TryAgain() =>
        retryAt > DateTime.UtcNow ? $"Try again after {retryAt.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)}." : "Try again later.";

    /// <summary>Finds a number for which the hash starts with enough zero bits.</summary>
    private static string Solve(string token, int difficulty, CancellationToken cancel)
    {
        using var hash = SHA256.Create();
        for (var number = 0; ; number++)
        {
            cancel.ThrowIfCancellationRequested();
            var nonce = number.ToString(CultureInfo.InvariantCulture);
            var digest = hash.ComputeHash(Encoding.UTF8.GetBytes($"{token}:{nonce}"));
            if (Enumerable.Range(0, difficulty).All(bit => (digest[bit / 8] & (0x80 >> (bit % 8))) == 0))
            {
                return nonce;
            }
        }
    }

    [DataContract]
    private sealed class Challenge
    {
        [DataMember(Name = "token", IsRequired = true)]
        public string Token { get; set; } = "";

        [DataMember(Name = "difficulty", IsRequired = true)]
        public int Difficulty { get; set; }
    }

    [DataContract]
    private sealed class Receipt
    {
        [DataMember(Name = "ok")]
        public bool IsAccepted { get; set; }

        [DataMember(Name = "reportId")]
        public string? Id { get; set; }
    }

    [DataContract]
    private sealed class Problem
    {
        [DataMember(Name = "error")]
        public string? Error { get; set; }
    }

    [DataContract]
    private sealed class Report
    {
        [DataMember(Name = "reportId")]
        public string Id { get; set; } = "";

        [DataMember(Name = "challengeToken")]
        public string Token { get; set; } = "";

        [DataMember(Name = "challengeNonce")]
        public string Nonce { get; set; } = "";

        [DataMember(Name = "project")]
        public string Project { get; set; } = "eddamarkdown";

        [DataMember(Name = "appVersion")]
        public string Version { get; set; } = "";

        [DataMember(Name = "os")]
        public string System { get; set; } = "";

        [DataMember(Name = "message")]
        public string Message { get; set; } = "";

        [DataMember(Name = "replyTo", EmitDefaultValue = false)]
        public string? ReplyTo { get; set; }

        /// <summary>The app has no logs.</summary>
        [DataMember(Name = "includeLogs")]
        public bool IncludesLogs { get; set; }
    }
}
