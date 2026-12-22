using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web;

namespace Poe2Assistant.App;

/// <summary>
/// Receives GGG's OAuth redirect on http://127.0.0.1:{port}/callback (loopback redirect for native apps, RFC 8252).
/// A plain TCP listener, so it needs no admin rights or URL ACL.
/// </summary>
sealed class OAuthLoopback : IDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public OAuthLoopback() => _listener.Start();

    public string RedirectUri => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/callback";

    public async Task<string> WaitForCodeAsync(string expectedState, CancellationToken ct)
    {
        while (true)
        {
            using var client = await _listener.AcceptTcpClientAsync(ct);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var target = (await reader.ReadLineAsync(ct) ?? "").Split(' ').ElementAtOrDefault(1) ?? "";
            if (!target.StartsWith("/callback", StringComparison.Ordinal)) { await RespondAsync(stream, 404, "Not found", ct); continue; }

            var q = HttpUtility.ParseQueryString(target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : "");
            if (q["error"] is { } error)
            {
                await RespondAsync(stream, 400, "Sign-in was not completed. You can close this tab.", ct);
                throw new InvalidOperationException($"GGG sign-in failed: {error} {q["error_description"]}");
            }
            if (q["state"] != expectedState || q["code"] is not { } code)
            {
                await RespondAsync(stream, 400, "Unexpected sign-in response. You can close this tab.", ct);
                throw new InvalidOperationException("GGG sign-in response did not match this request (state mismatch)");
            }
            await RespondAsync(stream, 200, "Signed in to PoE2 Assistant. You can close this tab.", ct);
            return code;
        }
    }

    static async Task RespondAsync(Stream s, int status, string text, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>PoE2 Assistant</title><p>{WebUtility.HtmlEncode(text)}</p>");
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await s.WriteAsync(head, ct);
        await s.WriteAsync(body, ct);
    }

    public void Dispose() => _listener.Stop();
}
