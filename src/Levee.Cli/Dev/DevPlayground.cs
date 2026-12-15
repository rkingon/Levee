using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Levee.Cli;

/// <summary>
/// The UI's playground: <c>POST /playground</c> runs one operation on a Host dev runs in Development, through that Host's own
/// <c>/ops</c>, its authentication and its principal's delegate, as a client of it would; without an operation, it lists the
/// catalog as that caller sees it. The credential is a Development token made from the claims given (the Host's
/// <c>AddLeveeDevelopment()</c> reads it) or, for a Host on Levee.Identity, which takes its own tokens alone, one pasted.
/// It goes only to a Host that proved, on the one connection it then rides, that it holds the run's token and maps Levee's
/// operations at <c>/ops</c>.
/// </summary>
internal static partial class DevPlayground
{
    /// <param name="Path">Where the Host answers its operations (its <c>o.Paths.Operations</c>, under any group it's mapped in): <see cref="Prefix"/> unless named.</param>
    internal sealed record Ask(string? Host, string? Operation, JsonElement? Input, IReadOnlyList<Claim>? Claims, string? Token, string? Path = null);

    internal sealed record Claim(string? Name, string? Value);

    /// <param name="Body">The Host's answer as it sent it, cut at <see cref="MaxAnswer"/> bytes where <paramref name="Truncated"/>.</param>
    internal sealed record Answer(string Host, string? Operation, int Status, string? ContentType, string Body, bool Truncated);

    internal const string Prefix = "/ops";

    internal const int MaxAnswer = 1024 * 1024;

    private const int MaxHello = 4096;

    private const int MaxClaims = 16;

    private const int MaxPasted = 16 * 1024;

    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    public static void Map(IEndpointRouteBuilder routes, DevCollector collector) =>
        routes.MapPost("/playground", async (HttpContext http) =>
        {
            Ask? ask;
            try
            {
                ask = await http.Request.ReadFromJsonAsync<Ask>(DevJson.Served, http.RequestAborted);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                ask = null;
            }
            if (ask is null)
            {
                return Refused(StatusCodes.Status400BadRequest,
                    "A playground call is {\"operation\": \"<your-operation>\", \"input\": {...}, \"claims\": [{\"name\": \"sub\", \"value\": \"<your-subject>\"}]}, or a \"token\" in place of the claims.");
            }
            var (status, message, answer) = await SendAsync(ask, collector.Run.Launches(), collector.Token, http.RequestAborted);
            return answer is not null ? Results.Json(answer, DevJson.Served) : Refused(status, message!);
        });

    internal static async Task<(int Status, string? Message, Answer? Answer)> SendAsync(Ask ask, IReadOnlyList<DevLaunch> launches, string token, CancellationToken ct)
    {
        if (ask.Operation is { } operation && (operation.Length > 200 || !OperationName().IsMatch(operation)))
        {
            return (StatusCodes.Status400BadRequest, $"'{operation}' isn't an operation's name. Fix: name one as the catalog does, notes.create.", null);
        }
        var path = ask.Path ?? Prefix;
        if ((AppPaths.Problem(path) ?? (path.Length > 256 ? "it's longer than a path is here" : null)) is { } problem)
        {
            return (StatusCodes.Status400BadRequest, $"'{path}' isn't where a Host answers its operations: {problem}. "
                + "Fix: name the Host's o.Paths.Operations, under any group it's mapped in: /ops unless it moved them.", null);
        }
        var (credential, unfit) = Credential(ask);
        if (unfit is not null)
        {
            return (StatusCodes.Status400BadRequest, unfit, null);
        }
        var (host, unchosen) = Choose(ask.Host, launches);
        if (host is null)
        {
            return unchosen!.Value;
        }
        if (host.SignsIn && ask.Token is null)
        {
            return (StatusCodes.Status400BadRequest, $"{host.Name} signs people in with Levee.Identity, which takes its own tokens alone, never a Development token. "
                + $"Fix: paste an access token {host.Name} issued (a device sign-in: LeveeDeviceSignIn) as the token, in place of the claims.", null);
        }
        if (!Uri.TryCreate(host.Url, UriKind.Absolute, out var at) || at.Scheme is not ("http" or "https") || !Loopback(at))
        {
            return (StatusCodes.Status400BadRequest, $"{host.Name} is listed at {host.Url}, which isn't on this machine's loopback: nothing is sent there.", null);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Deadline);
        var connection = new OneConnection();
        using var http = new HttpClient(connection.Handler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        if (await ProvenAsync(http, at, path, token, host.Name, deadline.Token) is { } unproven)
        {
            return (StatusCodes.Status502BadGateway, unproven, null);
        }
        var proven = connection.Written;
        using var request = new HttpRequestMessage(ask.Operation is null ? HttpMethod.Get : HttpMethod.Post,
            new Uri(at, ask.Operation is null ? path : $"{path}/{Uri.EscapeDataString(ask.Operation)}"))
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (ask.Operation is not null && ask.Input is { ValueKind: not JsonValueKind.Undefined } input)
        {
            request.Content = new StringContent(input.GetRawText(), Encoding.UTF8, "application/json");
        }
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var (body, truncated) = await ReadAsync(response.Content, MaxAnswer, deadline.Token);
            return (StatusCodes.Status200OK, null, new Answer(host.Name, ask.Operation, (int)response.StatusCode, response.Content.Headers.ContentType?.ToString(), body, truncated));
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            var why = e is OperationCanceledException ? $"No answer came within {Deadline.TotalSeconds:0} seconds" : $"{host.Name}'s connection closed";
            // Once any of the call's bytes left, the Host may have run it: it's said so, and never sent again.
            return connection.Written == proven
                ? (StatusCodes.Status502BadGateway, $"{why} before the call left, and no other connection is opened: nothing was sent. Fix: send it again.", null)
                : ask.Operation is null
                    ? (StatusCodes.Status502BadGateway, $"{why}: {host.Name}'s catalog wasn't read. Fix: list it again.", null)
                    : (e is OperationCanceledException ? StatusCodes.Status504GatewayTimeout : StatusCodes.Status502BadGateway,
                        $"{why} before its answer: {ask.Operation} may have run on {host.Name}. Fix: look for its call, dotnet levee dev trace --operation {ask.Operation}, before sending it again.", null);
        }
    }

    /// <summary>The bearer the Host is sent: the token pasted, or a Development token of the claims in their order (the first names who).</summary>
    private static (string Credential, string? Unfit) Credential(Ask ask)
    {
        const string Fix = "Fix: claims, as the Host's principal reads them ([{\"name\": \"sub\", \"value\": \"<your-subject>\"}]), or a token its own sign-in issued.";
        var claims = ask.Claims ?? [];
        if (ask.Token is not null)
        {
            var pasted = ask.Token.Trim();
            if (pasted.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                pasted = pasted["Bearer ".Length..].Trim();
            }
            return claims.Count > 0 ? ("", $"A playground call carries claims or a token, not both. {Fix}")
                : pasted.Length is 0 or > MaxPasted || pasted.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
                    ? ("", $"The token is one line, at most {MaxPasted} characters, without spaces. {Fix}")
                : (pasted, null);
        }
        if (claims.Count is 0 or > MaxClaims)
        {
            return ("", $"A playground call is made as someone: 1 to {MaxClaims} claims. {Fix}");
        }
        if (claims.Any(c => string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.Value)))
        {
            return ("", $"Each claim has a name and a value. {Fix}");
        }
        if (claims.GroupBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            return ("", $"The claim {twice.Key} is named twice: each is named once. {Fix}");
        }
        var made = DevelopmentToken.Make(claims.Select(c => KeyValuePair.Create(c.Name!, c.Value!)));
        return made.Length > DevelopmentToken.MaxLength
            ? ("", $"Those claims make a Development token past the {DevelopmentToken.MaxLength} characters the Host reads. Fix: fewer or shorter claims.")
            : (made, null);
    }

    /// <summary>The Host named (the only one, where none is): run by dev in Development, listening, and at one URL.</summary>
    private static (DevRunnable? Host, (int, string?, Answer?)? Refusal) Choose(string? named, IReadOnlyList<DevLaunch> launches)
    {
        var hosts = launches.SelectMany(l => l.Runnables).Where(r => !r.Web && r.Listens && r.Development && r.Url is not null)
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var listed = hosts.Count == 0 ? "" : $" ({string.Join(", ", hosts.Select(h => h.Key))})";
        var chosen = named is null ? hosts : [.. hosts.Where(h => string.Equals(h.Key, named, StringComparison.OrdinalIgnoreCase))];
        switch (chosen)
        {
            case [] when named is null:
                return (null, (StatusCodes.Status404NotFound, "No Host dotnet levee dev runs in Development listens, so there's no /ops to call. Fix: run the Host with dotnet levee dev.", null));
            case []:
                return (null, (StatusCodes.Status404NotFound, $"{named} isn't a Host dotnet levee dev runs in Development that listens{listed}. Fix: name one of those.", null));
            case [var one] when one.Select(r => r.Url!.TrimEnd('/')).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1:
                return (null, (StatusCodes.Status409Conflict, $"{one.Key} runs at several URLs ({string.Join(", ", one.Select(r => r.Url).Distinct())}), one per dotnet levee dev of the checkout: "
                    + "a call goes to one. Fix: stop the second dotnet levee dev.", null));
            case [var one]:
                return (one.First(), null);
            default:
                return (null, (StatusCodes.Status409Conflict, $"Several Hosts dotnet levee dev runs listen{listed}: a call goes to one. Fix: name it, \"host\": \"{chosen[0].Key}\".", null));
        }
    }

    /// <summary>Null where what answers at <paramref name="at"/> is the run's Host with Levee's operations at <paramref name="path"/>; else why nothing was sent.</summary>
    private static async Task<string?> ProvenAsync(HttpClient http, Uri at, string path, string token, string name, CancellationToken ct)
    {
        var challenge = DevReplay.Nonce();
        var asked = new Uri(at, $"{path}?c={challenge}");
        using var hello = new HttpRequestMessage(new HttpMethod(DevReplay.HelloMethod), asked)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        string? proof = null;
        try
        {
            using var answered = await http.SendAsync(hello, HttpCompletionOption.ResponseHeadersRead, ct);
            if (answered.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                return $"{name} at {at} has no Levee operations at {path} under dotnet levee dev: nothing was sent. Fix: name where it answers them, its "
                    + "o.Paths.Operations under any group it maps them in, and run the Host with dotnet levee dev in Development.";
            }
            var (body, truncated) = await ReadAsync(answered.Content, MaxHello, ct);
            if (answered.IsSuccessStatusCode && !truncated)
            {
                using var json = JsonDocument.Parse(body);
                proof = json.RootElement.TryGetProperty("proof", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return $"{name} isn't answering at {at}: nothing was sent. Fix: dotnet levee dev, with {name} up, then this again.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return $"{name} didn't answer at {at}: nothing was sent.";
        }
        catch (JsonException)
        {
        }
        return DevReplay.Same(DevReplay.OperationsHello(token, challenge, at.Authority, asked.AbsolutePath), proof) ? null
            : $"What answers at {at} isn't {name} as this run started it (it doesn't hold the run's token): nothing was sent. Fix: restart dotnet levee dev.";
    }

    /// <summary>At most <paramref name="cap"/> bytes, read as they come: a length the sender claims is never trusted.</summary>
    internal static async Task<(string Text, bool Truncated)> ReadAsync(HttpContent content, int cap, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[cap + 1];
        var read = 0;
        int n;
        while (read < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(read), ct)) > 0)
        {
            read += n;
        }
        return (Encoding.UTF8.GetString(buffer, 0, Math.Min(read, cap)), read > cap);
    }

    /// <summary>
    /// One connection, counted: the hello and the call ride the socket the hello proved, and a second socket is refused, so a
    /// process that takes the Host's port after the hello never receives the credential; what's written on it tells a call
    /// that never left from one the Host may have run.
    /// </summary>
    internal sealed class OneConnection
    {
        private long _written;
        private int _opened;

        public long Written => Interlocked.Read(ref _written);

        public HttpMessageHandler Handler() => new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            MaxConnectionsPerServer = 1,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            PooledConnectionLifetime = Timeout.InfiniteTimeSpan,
            PooledConnectionIdleTimeout = Deadline,
            ConnectCallback = async (context, ct) =>
            {
                if (Interlocked.Increment(ref _opened) > 1)
                {
                    throw new IOException("The proven connection closed; no other is opened.");
                }
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(context.DnsEndPoint, ct);
                    return new Counted(new NetworkStream(socket, ownsSocket: true), this);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };

        private sealed class Counted(Stream inner, OneConnection connection) : Stream
        {
            public override bool CanRead => inner.CanRead;

            public override bool CanSeek => false;

            public override bool CanWrite => inner.CanWrite;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override void Flush() => inner.Flush();

            public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

            public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

            public override int Read(Span<byte> buffer) => inner.Read(buffer);

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count)
            {
                Interlocked.Add(ref connection._written, count);
                inner.Write(buffer, offset, count);
            }

            public override void Write(ReadOnlySpan<byte> buffer)
            {
                Interlocked.Add(ref connection._written, buffer.Length);
                inner.Write(buffer);
            }

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                Interlocked.Add(ref connection._written, count);
                return inner.WriteAsync(buffer, offset, count, cancellationToken);
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Interlocked.Add(ref connection._written, buffer.Length);
                return inner.WriteAsync(buffer, cancellationToken);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    inner.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }

    private static bool Loopback(Uri at) =>
        string.Equals(at.Host, "localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(at.Host, out var address) && IPAddress.IsLoopback(address));

    private static IResult Refused(int status, string message) => Results.Json(new { message }, DevJson.Served, statusCode: status);

    // As the catalog names an operation (OperationGenerator's grammar).
    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationName();
}
