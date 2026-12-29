using System.Net;
using System.Net.Http;
using System.Text;

namespace EddaMarkdown.Tests;

/// <summary>Answers requests without a network.</summary>
internal sealed class StubServer(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
{
    /// <summary>The path and body of every request.</summary>
    public List<(string Path, string Body)> Requests { get; } = [];

    public HttpResponseMessage Answer(HttpRequestMessage request, string body) => answer(request, body);

    public static HttpResponseMessage Text(string text, HttpStatusCode status = HttpStatusCode.OK, string type = "text/plain") =>
        new(status) { Content = new StringContent(text, new UTF8Encoding(false), type) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
        Requests.Add((request.RequestUri.AbsolutePath, body));
        return answer(request, body);
    }
}
