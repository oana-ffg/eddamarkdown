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

internal enum OwnerTokenStatus { Absent, Present, Failed }

internal readonly struct OwnerTokenLookup(OwnerTokenStatus status, string? token = null)
{
    public OwnerTokenStatus Status { get; } = status;
    public string? Token { get; } = token;
    public static OwnerTokenLookup Absent { get; } = new(OwnerTokenStatus.Absent);
    public static OwnerTokenLookup Failed { get; } = new(OwnerTokenStatus.Failed);
    public static OwnerTokenLookup Present(string token) => new(OwnerTokenStatus.Present, token);
}

/// <summary>
/// Sends what the user wrote to the developer, through a service that turns it into an email. It asks for a
/// small calculation first, which keeps spam away without an account.
/// </summary>
internal sealed class IssueReporter(HttpMessageHandler handler, Func<OwnerTokenLookup>? ownerToken = null)
{
    public const string Issues = "https://github.com/oana-ffg/eddamarkdown/issues";
    public const int LongestMessage = 4000;
    private const int HardestCalculation = 24;
    private const string Service = "https://issue-intake.firefungames.workers.dev/v1/";

    private readonly HttpClient client = new(handler);
    private readonly Dictionary<(string Message, string ReplyTo), Guid> attempts = [];
    private DateTime retryAt;

    /// <summary>For the whole app, because a report that is sent again needs to be recognized.</summary>
    public static IssueReporter Shared { get; } = new(
        new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false },
        ReadWindowsOwnerToken);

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
        if (!attempts.TryGetValue((message, replyTo), out var id))
        {
            // Trying the same report again keeps its number, so that it cannot arrive twice.
            attempts[(message, replyTo)] = id = Guid.NewGuid();
        }
        try
        {
            if (!await TrySend(id, message, replyTo, cancel) && !await TrySend(id, message, replyTo, cancel))
            {
                throw new IssueReportException("The service did not accept the report. Try again.");
            }
            attempts.Remove((message, replyTo));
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
        using var request = new HttpRequestMessage(HttpMethod.Post, Service + "reports")
        {
            Content = new ByteArrayContent(Json.Write(new Report
            {
                Id = id.ToString(),
                Token = challenge.Token,
                Nonce = nonce,
                Version = Version,
                System = System,
                Message = message,
                ReplyTo = replyTo.Length == 0 ? null : replyTo,
            }))
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (ownerToken is not null)
        {
            var lookup = ownerToken();
            if (lookup.Status == OwnerTokenStatus.Failed)
            {
                throw new IssueReportException("Could not read the local reporter token from Windows Credential Manager.");
            }
            if (lookup.Status == OwnerTokenStatus.Present)
            {
                var owner = ValidateOwnerToken(lookup.Token);
                if (owner is null)
                {
                    throw new IssueReportException("Could not read the local reporter token from Windows Credential Manager.");
                }
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner);
            }
        }
        using var answer = await client.SendAsync(request, cancel);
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
        (HttpStatusCode.Unauthorized, _) => new("The local reporter token was rejected by the service."),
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

    internal static string? ValidateOwnerToken(string? raw)
    {
        if (raw is null || raw.Length == 0) return null;
        var trimmed = raw.TrimEnd('\r', '\n');
        if (trimmed.Length == 0) return null;
        foreach (var ch in trimmed)
        {
            if (ch < 0x21 || ch > 0x7E) return null;
        }
        return trimmed;
    }

    private static OwnerTokenLookup ReadWindowsOwnerToken()
    {
        const int ErrorNotFound = 1168;
        if (!CredRead("com.firefungames.issue-intake", 1, 0, out var pointer))
        {
            return Marshal.GetLastWin32Error() == ErrorNotFound
                ? OwnerTokenLookup.Absent
                : OwnerTokenLookup.Failed;
        }
        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(pointer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0 || credential.CredentialBlobSize > 4096)
                return OwnerTokenLookup.Failed;
            var bytes = new byte[credential.CredentialBlobSize];
            try
            {
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                if (bytes.Length % 2 == 0)
                {
                    var utf16 = ValidateOwnerToken(Encoding.Unicode.GetString(bytes));
                    if (utf16 is not null) return OwnerTokenLookup.Present(utf16);
                }
                if (Array.IndexOf(bytes, (byte)0) < 0)
                {
                    var utf8 = ValidateOwnerToken(Encoding.UTF8.GetString(bytes));
                    if (utf8 is not null) return OwnerTokenLookup.Present(utf8);
                }
                return OwnerTokenLookup.Failed;
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }
        finally { CredFree(pointer); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)] public string? TargetName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        [MarshalAs(UnmanagedType.LPWStr)] public string? TargetAlias;
        [MarshalAs(UnmanagedType.LPWStr)] public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    private static extern void CredFree(IntPtr credential);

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
