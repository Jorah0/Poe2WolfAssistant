using System.Net;

namespace Poe2Assistant.Tests;

/// <summary>Test HttpMessageHandler: records requests (with body text) and answers from a queue.</summary>
sealed class FakeHttp : HttpMessageHandler
{
    public readonly List<(HttpRequestMessage Request, string? Body)> Requests = [];
    readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _answers = new();

    public FakeHttp Reply(HttpStatusCode code, string body = "", Action<HttpResponseMessage>? tweak = null)
    {
        _answers.Enqueue(_ => { var r = new HttpResponseMessage(code) { Content = new StringContent(body) }; tweak?.Invoke(r); return r; });
        return this;
    }

    public FakeHttp Throw(Exception e) { _answers.Enqueue(_ => throw e); return this; }

    public HttpClient Client(string? baseAddress = null) =>
        new(this) { BaseAddress = baseAddress is null ? null : new Uri(baseAddress) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add((request, request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
        return _answers.Dequeue()(request);
    }
}
