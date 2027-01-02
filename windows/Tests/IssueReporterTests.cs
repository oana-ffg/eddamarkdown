using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EddaMarkdown.Online;

namespace EddaMarkdown.Tests;

[TestClass]
public class IssueReporterTests
{
    /// <summary>Answers to reports with a number, in this order.</summary>
    private readonly Queue<Func<string, HttpResponseMessage>> answers = new();
    private readonly StubServer server;
    private readonly IssueReporter reporter;

    public IssueReporterTests()
    {
        server = new((request, body) => request.Method == HttpMethod.Get
            ? Json("{\"token\":\"t0ken\",\"difficulty\":10,\"expiresAt\":\"2030-01-01T00:00:00Z\"}")
            : answers.Dequeue()(Field(body, "reportId")));
        reporter = new IssueReporter(server);
    }

    private IEnumerable<string> Reports => server.Requests.Where(request => request.Path == "/v1/reports").Select(request => request.Body);

    [TestMethod]
    public async Task AReportHasWhatTheServiceNeeds()
    {
        answers.Enqueue(Receipt);
        await reporter.Send("It \"broke\"\n🐈", "me@example.com", CancellationToken.None);
        var report = Reports.Single();
        StringAssert.Contains(report, "\"project\":\"eddamarkdown\"");
        StringAssert.Contains(report, "\"message\":\"It \\\"broke\\\"\\n\\ud83d\\udc08\"");
        StringAssert.Contains(report, "\"replyTo\":\"me@example.com\"");
        StringAssert.Contains(report, "\"includeLogs\":false");
        StringAssert.Contains(report, $"\"appVersion\":\"{IssueReporter.Version}\"");
        StringAssert.StartsWith(IssueReporter.System, "Microsoft Windows 10.");
        using var hash = SHA256.Create();
        var digest = hash.ComputeHash(Encoding.UTF8.GetBytes($"t0ken:{Field(report, "challengeNonce")}"));
        Assert.AreEqual(0, digest[0]);
        Assert.IsLessThan(64, digest[1]);
    }

    [TestMethod]
    public async Task WithoutAnAddressThereIsNoField()
    {
        answers.Enqueue(Receipt);
        await reporter.Send("text", "", CancellationToken.None);
        Assert.DoesNotContain("replyTo", Reports.Single());
    }

    [TestMethod]
    public async Task AnExpiredCalculationIsRepeatedOnce()
    {
        answers.Enqueue(_ => Problem("invalid_challenge", HttpStatusCode.BadRequest));
        answers.Enqueue(Receipt);
        await reporter.Send("text", "", CancellationToken.None);
        Assert.AreEqual(2, Reports.Count());

        answers.Enqueue(_ => Problem("invalid_challenge", HttpStatusCode.BadRequest));
        answers.Enqueue(_ => Problem("invalid_challenge", HttpStatusCode.BadRequest));
        await Refused("other text", "did not accept");
        Assert.AreEqual(4, Reports.Count());
    }

    [TestMethod]
    public async Task OnlyTheSameReportKeepsItsNumber()
    {
        for (var i = 0; i < 4; i++)
        {
            answers.Enqueue(_ => Problem("service_unavailable", HttpStatusCode.ServiceUnavailable));
        }
        await Refused("text", "could not deliver");
        await Refused("text", "could not deliver");
        await Refused("other text", "could not deliver");
        await Refused("text", "could not deliver");
        var numbers = Reports.Select(report => Field(report, "reportId")).ToArray();
        Assert.AreEqual(numbers[0], numbers[1]);
        Assert.AreNotEqual(numbers[1], numbers[2]);
        Assert.AreEqual(numbers[0], numbers[3]);
    }

    [TestMethod]
    public async Task TheServiceGetsThePauseItAsksFor()
    {
        var answer = Problem("rate_limited", (HttpStatusCode)429);
        answer.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
        answers.Enqueue(_ => answer);
        await Refused("text", "too many reports. Try again after");
        await Refused("text", "needs a pause");
        Assert.AreEqual(1, Reports.Count());
    }

    [TestMethod]
    [DataRow(400, "invalid_report", "email address")]
    [DataRow(429, "duplicate_report", "a short time ago")]
    [DataRow(409, "report_pending", "still delivering")]
    [DataRow(502, "delivery_failed", "Try again later")]
    public async Task ProblemsAreExplained(int status, string code, string expected)
    {
        answers.Enqueue(_ => Problem(code, (HttpStatusCode)status));
        await Refused("text", expected);
    }

    [TestMethod]
    public async Task OtherAnswersAreExplained()
    {
        answers.Enqueue(_ => StubServer.Text("<html>", HttpStatusCode.BadGateway, "text/html"));
        await Refused("text", "could not deliver");
        answers.Enqueue(_ => Json("not JSON", HttpStatusCode.BadGateway));
        await Refused("text", "does not understand");
    }

    [TestMethod]
    [DataRow("<html>")]
    [DataRow("null")]
    [DataRow("{\"ok\":true}")]
    [DataRow("{\"ok\":true,\"reportId\":\"6d2e5f45-7966-4aae-b65e-0edfad191f7b\"}")]
    public async Task OnlyAReceiptForThisReportCounts(string receipt)
    {
        answers.Enqueue(_ => Json(receipt));
        await Refused("text", "does not understand");
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("{\"token\":\"t\",\"difficulty\":-1}")]
    [DataRow("{\"token\":\"t\",\"difficulty\":25}")]
    public async Task ImpossibleCalculationsAreRefused(string challenge)
    {
        var reporter = new IssueReporter(new StubServer((_, _) => Json(challenge)));
        var error = await Assert.ThrowsExactlyAsync<IssueReportException>(() => reporter.Send("text", "", CancellationToken.None));
        StringAssert.Contains(error.Message, "does not understand");
    }

    [TestMethod]
    public async Task APauseCountsEvenWithABrokenAnswer()
    {
        var answer = Json("not JSON", (HttpStatusCode)429);
        answer.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
        answers.Enqueue(_ => answer);
        await Refused("text", "does not understand");
        await Refused("text", "needs a pause");
    }

    [TestMethod]
    public async Task AMissingConnectionIsExplained()
    {
        var offline = new IssueReporter(new StubServer((_, _) => throw new HttpRequestException("No network.")));
        var error = await Assert.ThrowsExactlyAsync<IssueReportException>(() => offline.Send("text", "", CancellationToken.None));
        StringAssert.Contains(error.Message, "No network.");
    }

    [TestMethod]
    public async Task ClosingTheWindowStopsTheCalculation()
    {
        using var closing = new CancellationTokenSource();
        var hard = new IssueReporter(new StubServer((_, _) =>
        {
            closing.CancelAfter(50);
            return Json("{\"token\":\"t\",\"difficulty\":24}");
        }));
        await Assert.ThrowsAsync<OperationCanceledException>(() => hard.Send("text", "", closing.Token));
    }

    [TestMethod]
    public async Task AttachesOwnerBearerTokenOnlyToReportPostAndSurfacesUnauthorized()
    {
        var authHeaders = new List<string?>();
        var authed = new IssueReporter(new StubServer((request, body) =>
        {
            authHeaders.Add(request.Headers.Authorization?.ToString());
            return request.Method == HttpMethod.Get
                ? Json("{\"token\":\"t\",\"difficulty\":0}")
                : Receipt(Field(body, "reportId"));
        }), () => OwnerTokenLookup.Present("edda_win_token\r\n"));
        await authed.Send("text", "", CancellationToken.None);
        CollectionAssert.AreEqual(new string?[] { null, "Bearer edda_win_token" }, authHeaders);

        var rejected = new IssueReporter(new StubServer((request, _) =>
            request.Method == HttpMethod.Get
                ? Json("{\"token\":\"t\",\"difficulty\":0}")
                : Problem("unauthorized", HttpStatusCode.Unauthorized)), () => OwnerTokenLookup.Present("revoked"));
        var error = await Assert.ThrowsExactlyAsync<IssueReportException>(() => rejected.Send("text", "", CancellationToken.None));
        StringAssert.Contains(error.Message, "reporter token was rejected");

        var postedOnFailure = false;
        var credFail = new IssueReporter(new StubServer((request, _) =>
        {
            if (request.Method == HttpMethod.Post) postedOnFailure = true;
            return Json("{\"token\":\"t\",\"difficulty\":0}");
        }), () => OwnerTokenLookup.Failed);
        var credError = await Assert.ThrowsExactlyAsync<IssueReportException>(() => credFail.Send("text", "", CancellationToken.None));
        StringAssert.Contains(credError.Message, "Windows Credential Manager");
        Assert.IsFalse(postedOnFailure);
        Assert.IsNull(IssueReporter.ValidateOwnerToken("bad token"));
    }

    private async Task Refused(string message, string expected)
    {
        var error = await Assert.ThrowsExactlyAsync<IssueReportException>(() => reporter.Send(message, "", CancellationToken.None));
        StringAssert.Contains(error.Message, expected);
    }

    private static string Field(string json, string name) => Regex.Match(json, $"\"{name}\":\"([^\"]*)\"").Groups[1].Value;

    private static HttpResponseMessage Receipt(string id) => Json($"{{\"ok\":true,\"reportId\":\"{id}\"}}", HttpStatusCode.Created);

    private static HttpResponseMessage Problem(string code, HttpStatusCode status) => Json($"{{\"ok\":false,\"error\":\"{code}\"}}", status);

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        StubServer.Text(json, status, "application/json");
}
