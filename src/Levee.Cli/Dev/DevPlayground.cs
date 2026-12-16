using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Levee.Cli;

/// <summary>
/// The UI's playground: <c>POST /playground</c> runs one operation on a Host dev runs in Development, through that Host's own
/// operations (where the call names them, else where the Host says it maps them, else <c>/ops</c>), its authentication and
/// its principal's delegate, as a client of it would; without an operation, it lists the catalog as that caller sees it.
/// The credential is a Development token made from the claims given (read by a Host that registers <c>AddLeveeDevelopment()</c>),
/// a token pasted (a Host on Levee.Identity takes its own tokens alone), or none, to call as anyone.
/// It goes only to a Host that proved, on the one connection it then rides, that it holds the credential this run handed
/// it and maps Levee's operations at that path.
/// </summary>
internal static partial class DevPlayground
{
    /// <param name="Path">Where the Host answers its operations (its <c>o.Paths.Operations</c>, under any group it's mapped in): where the Host says, unless named.</param>
    internal sealed record Ask(string? Host, string? Operation, JsonElement? Input, IReadOnlyList<Claim>? Claims, string? Token, string? Path = null);

    internal sealed record Claim(string? Name, string? Value);

    /// <param name="Body">The Host's answer as it sent it, cut at <see cref="MaxAnswer"/> bytes where <paramref name="Truncated"/>.</param>
    /// <param name="Path">Where the call went: the Host's operations.</param>
    internal sealed record Answer(string Host, string? Operation, int Status, string? ContentType, string Body, bool Truncated, string Path);

    internal const string Prefix = "/ops";

    internal const int MaxAnswer = 1024 * 1024;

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
        var named = string.IsNullOrWhiteSpace(ask.Path) ? null : ask.Path;
        if (named is not null && AppPaths.Problem(named) is { } problem)
        {
            return (StatusCodes.Status400BadRequest, $"'{named}' isn't where a Host answers its operations: {problem}. "
                + "Fix: name the Host's o.Paths.Operations, under any group it's mapped in: /ops unless it moved them.", null);
        }
        var (credential, made, unfit) = Credential(ask);
        if (unfit is not null)
        {
            return (StatusCodes.Status400BadRequest, unfit, null);
        }
        var (chosen, unchosen) = Choose(ask.Host, launches);
        if (chosen is not { } pick)
        {
            return unchosen!.Value;
        }
        var (launch, host) = pick;
        // The Host's own credential, never the run's: a listener holding another Host's can't prove itself this one.
        var key = DevCollector.HostCredential(token, launch, host.Project);
        if (host.SignsIn && made)
        {
            return (StatusCodes.Status400BadRequest, $"{host.Name} signs people in with Levee.Identity, which takes its own tokens alone, never a Development token. "
                + $"Fix: paste an access token {host.Name} issued (a device sign-in: LeveeDeviceSignIn) as the token, in place of the claims; or neither, to call as anyone.", null);
        }
        if (!Uri.TryCreate(host.Url, UriKind.Absolute, out var at) || at.Scheme is not ("http" or "https") || !DevHostConnection.Loopback(at))
        {
            return (StatusCodes.Status400BadRequest, $"{host.Name} is listed at {host.Url}, which isn't on this machine's loopback: nothing is sent there.", null);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Deadline);
        var connection = new DevHostConnection();
        using var http = new HttpClient(connection.Handler(Deadline), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        var path = named;
        try
        {
            if (path is null)
            {
                var (found, unfound) = await FoundAsync(http, at, key, host.Name, deadline.Token);
                if (unfound is not null)
                {
                    return unfound.Value;
                }
                path = found ?? Prefix;
            }
            if (await ProvenAsync(http, at, path, key, host.Name, deadline.Token) is { } unproven)
            {
                return (StatusCodes.Status502BadGateway, unproven, null);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The deadline, not the caller: nothing of the call has left before the Host is proved.
            return (StatusCodes.Status502BadGateway, $"{host.Name} didn't answer at {at} within {Deadline.TotalSeconds:0} seconds: nothing was sent.", null);
        }
        var proven = connection.Written;
        using var request = DevHostConnection.Request(ask.Operation is null ? HttpMethod.Get : HttpMethod.Post,
            new Uri(at, ask.Operation is null ? path : $"{path}/{Uri.EscapeDataString(ask.Operation)}"));
        if (credential is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        }
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (ask.Operation is not null && ask.Input is { ValueKind: not JsonValueKind.Undefined } input)
        {
            request.Content = new StringContent(input.GetRawText(), Encoding.UTF8, "application/json");
        }
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var (body, truncated) = await DevHostConnection.ReadAsync(response.Content, MaxAnswer, deadline.Token);
            return (StatusCodes.Status200OK, null, new Answer(host.Name, ask.Operation, (int)response.StatusCode, response.Content.Headers.ContentType?.ToString(), body, truncated, path));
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

    /// <summary>
    /// The bearer the Host is sent: the token pasted, a Development token of the claims in their order (the first names who,
    /// <paramref name="Made"/>), or none where neither is given, so the Host's principal is no one's (an operation anyone may call).
    /// </summary>
    private static (string? Credential, bool Made, string? Unfit) Credential(Ask ask)
    {
        const string Fix = "Fix: claims, as the Host's principal reads them ([{\"name\": \"sub\", \"value\": \"<your-subject>\"}]), a token its own sign-in issued, or neither, to call as anyone.";
        var claims = ask.Claims ?? [];
        var pasted = ask.Token?.Trim();
        if (pasted is not null && (pasted.Equals("Bearer", StringComparison.OrdinalIgnoreCase) || pasted.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)))
        {
            pasted = pasted["Bearer".Length..].Trim();
        }
        if (string.IsNullOrEmpty(pasted))
        {
            pasted = null;
        }
        if (pasted is not null)
        {
            return claims.Count > 0 ? (null, false, $"A playground call carries claims or a token, not both. {Fix}")
                : pasted.Length > MaxPasted || pasted.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
                    ? (null, false, $"The token is one line, at most {MaxPasted} characters, without spaces. {Fix}")
                : (pasted, false, null);
        }
        if (claims.Count == 0)
        {
            return (null, false, null);
        }
        if (claims.Count > MaxClaims)
        {
            return (null, false, $"A playground call carries {MaxClaims} claims at most. {Fix}");
        }
        if (claims.Any(c => string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.Value)))
        {
            return (null, false, $"Each claim has a name and a value. {Fix}");
        }
        if (claims.GroupBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            return (null, false, $"The claim {twice.Key} is named twice: each is named once. {Fix}");
        }
        var made = DevelopmentToken.Make(claims.Select(c => KeyValuePair.Create(c.Name!, c.Value!)));
        return made.Length > DevelopmentToken.MaxLength
            ? (null, false, $"Those claims make a Development token past the {DevelopmentToken.MaxLength} characters the Host reads. Fix: fewer or shorter claims.")
            : (made, true, null);
    }

    /// <summary>The Host named (the only one, where none is): run by dev in Development, listening, and at one URL.</summary>
    private static ((string Launch, DevRunnable Host)? Chosen, (int, string?, Answer?)? Refusal) Choose(string? named, IReadOnlyList<DevLaunch> launches)
    {
        var hosts = launches.SelectMany(l => l.Runnables.Where(r => !r.Web && r.Listens && r.Development && r.Url is not null).Select(r => (Launch: l.Id, Host: r)))
            .GroupBy(r => r.Host.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var listed = hosts.Count == 0 ? "" : $" ({string.Join(", ", hosts.Select(h => h.Key))})";
        var chosen = named is null ? hosts : [.. hosts.Where(h => string.Equals(h.Key, named, StringComparison.OrdinalIgnoreCase))];
        switch (chosen)
        {
            case [] when named is null:
                return (null, (StatusCodes.Status404NotFound, "No Host dotnet levee dev runs in Development listens, so there's no /ops to call. Fix: run the Host with dotnet levee dev.", null));
            case []:
                return (null, (StatusCodes.Status404NotFound, $"{named} isn't a Host dotnet levee dev runs in Development that listens{listed}. Fix: name one of those.", null));
            // Each launch hands its Host its own credential: one name in two launches is two Hosts, at one URL or several.
            case [var one] when one.Count() > 1:
                return (null, (StatusCodes.Status409Conflict, $"{one.Key} runs under several dotnet levee devs of the checkout ({string.Join(", ", one.Select(r => r.Host.Url).Distinct())}): "
                    + "a call goes to one. Fix: stop the second dotnet levee dev.", null));
            case [var one]:
                return (one.First(), null);
            default:
                return (null, (StatusCodes.Status409Conflict, $"Several Hosts dotnet levee dev runs listen{listed}: a call goes to one. Fix: name it, \"host\": \"{chosen[0].Key}\".", null));
        }
    }

    /// <summary>
    /// Where the Host says it maps its operations, proved with its own credential over the paths it names: null where it says
    /// nothing it proves (a Host of an earlier Levee, or operations mapped only in a group or a branch), which the path's
    /// own proof then checks; else why nothing was sent.
    /// </summary>
    private static async Task<(string? Path, (int, string?, Answer?)? Refusal)> FoundAsync(HttpClient http, Uri at, string token, string name, CancellationToken ct)
    {
        var challenge = DevReplay.Nonce();
        using var asked = DevHostConnection.Request(new HttpMethod(DevReplay.PathsMethod), new Uri(at, $"/?c={challenge}"));
        IReadOnlyList<string>? paths = null;
        string? proof = null;
        try
        {
            using var answered = await http.SendAsync(asked, HttpCompletionOption.ResponseHeadersRead, ct);
            var (body, truncated) = await DevHostConnection.ReadAsync(answered.Content, DevHostConnection.MaxHello, ct);
            if (!answered.IsSuccessStatusCode || truncated)
            {
                return (null, null);
            }
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }
            if (json.RootElement.TryGetProperty("paths", out var named) && named.ValueKind == JsonValueKind.Array
                && named.EnumerateArray().All(p => p.ValueKind == JsonValueKind.String) && named.GetArrayLength() <= DevReplay.MostPaths)
            {
                paths = [.. named.EnumerateArray().Select(p => p.GetString()!)];
            }
            proof = json.RootElement.TryGetProperty("proof", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return (null, (StatusCodes.Status502BadGateway, $"{name} isn't answering at {at}: nothing was sent. Fix: dotnet levee dev, with {name} up, then this again.", null));
        }
        catch (JsonException)
        {
        }
        // Unproved, it's no word of the Host's (an app's own fallback answering every method, say): the path's own proof decides.
        if (paths is null || !DevReplay.Same(DevReplay.OperationsPaths(token, challenge, at.Authority, paths), proof))
        {
            return (null, null);
        }
        return paths.Where(p => AppPaths.Problem(p) is null).ToList() switch
        {
            [] => (null, null),
            [var one] => (one, null),
            var several => (null, (StatusCodes.Status409Conflict, $"{name} maps Levee's operations at {string.Join(", ", several)}: a call goes to one. "
                + $"Fix: name it, \"path\": \"{several[0]}\".", null)),
        };
    }

    /// <summary>Null where what answers at <paramref name="at"/> is the run's Host with Levee's operations at <paramref name="path"/>; else why nothing was sent.</summary>
    private static async Task<string?> ProvenAsync(HttpClient http, Uri at, string path, string token, string name, CancellationToken ct)
    {
        var challenge = DevReplay.Nonce();
        var asked = new Uri(at, $"{path}?c={challenge}");
        using var hello = DevHostConnection.Request(new HttpMethod(DevReplay.HelloMethod), asked);
        string? proof = null;
        try
        {
            using var answered = await http.SendAsync(hello, HttpCompletionOption.ResponseHeadersRead, ct);
            if (answered.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                return $"{name} at {at} has no Levee operations at {path} under dotnet levee dev: nothing was sent. Fix: name where it answers them, its "
                    + "o.Paths.Operations under any group it maps them in, and run the Host with dotnet levee dev in Development.";
            }
            var (body, truncated) = await DevHostConnection.ReadAsync(answered.Content, DevHostConnection.MaxHello, ct);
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
        catch (JsonException)
        {
        }
        return DevReplay.Same(DevReplay.OperationsHello(token, challenge, at.Authority, asked.AbsolutePath), proof) ? null
            : $"What answers at {at} isn't {name} as this run started it (it doesn't hold the credential this run handed it): nothing was sent. Fix: restart dotnet levee dev.";
    }

    private static IResult Refused(int status, string message) => Results.Json(new { message }, DevJson.Served, statusCode: status);

    // As the catalog names an operation (OperationGenerator's grammar).
    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationName();
}
