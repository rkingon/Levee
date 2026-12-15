using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.AspNetCore;

/// <summary>On a webhook's endpoint: the source whose deliveries it takes, and the root its connection is a row of.</summary>
internal sealed record WebhookRoute(Type Source, string? Root);

/// <summary>On the operations' <c>POST {name}</c>: what a webhook's route is checked apart from as the Host starts.</summary>
internal sealed class OperationsSend
{
    public static readonly OperationsSend Instance = new();
}

/// <summary>A request the collector replayed, its mark checked: signed for its connection by the route, or a fixture sent as it is.</summary>
internal sealed record DevReplayed(bool Fixture);

/// <summary>
/// <c>dotnet levee dev inbound</c>'s way through a Host's webhook route: present only where dev handed the Host its collector
/// (<see cref="DevHandoff"/>), so a Host built and deployed as it always is has none. Runs after routing chose the endpoint
/// and before it runs: a request carrying a replay's mark is refused unless the mark is the collector's for this Host, this
/// path and these bytes, used once, and the endpoint chosen is a webhook's; one without a mark passes untouched, as a vendor's.
/// </summary>
internal static class DevWebhookReplay
{
    private const string Attached = "Levee.DevWebhookReplay";

    private static readonly ConcurrentDictionary<string, DateTimeOffset> Seen = new(StringComparer.Ordinal);

    /// <summary>
    /// Added once, on the app itself: a webhook mapped only within a route group can't reach the app's pipeline, so the
    /// collector's hello finds none there and says so.
    /// </summary>
    public static void Attach(IEndpointRouteBuilder endpoints)
    {
        if (endpoints is not IApplicationBuilder app || app.Properties.ContainsKey(Attached) || endpoints.ServiceProvider.GetService<DevHandoff>() is not { } handoff)
        {
            return;
        }
        app.Properties[Attached] = true;
        var time = endpoints.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
        app.Use(next => context => HandleAsync(context, next, handoff.Token, time));
    }

    internal static async Task HandleAsync(HttpContext context, RequestDelegate next, string token, TimeProvider time)
    {
        var request = context.Request;
        // The operations' hello is an endpoint of theirs; every other is the webhook replay's.
        if (string.Equals(request.Method, DevReplay.HelloMethod, StringComparison.Ordinal)
            && context.GetEndpoint()?.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(DevReplay.HelloMethod) != true)
        {
            var challenge = request.Query["c"].ToString();
            await (challenge.Length is 0 or > 256
                ? Answer(context, StatusCodes.Status400BadRequest, "A hello names its challenge: ?c=<challenge>.")
                : context.Response.WriteAsJsonAsync(new { proof = DevReplay.Hello(token, challenge, request.Host.Value ?? "") }, context.RequestAborted));
            return;
        }
        if (!request.Headers.TryGetValue(DevReplay.Header, out var marked))
        {
            await next(context);
            return;
        }
        if (await Refusal(context, marked.ToString(), token, time) is { } refused)
        {
            await Answer(context, refused.Status, refused.Message);
            return;
        }
        // Checked after the mark, so nothing about the Host's routes is told to a request that isn't the collector's.
        if (context.GetEndpoint()?.Metadata.GetMetadata<WebhookRoute>() is null)
        {
            await Answer(context, StatusCodes.Status404NotFound,
                $"{request.Path} isn't a webhook route on this Host: nothing ran. Fix: name the route MapLeveeWebhook maps, its connection in it: /webhooks/<your-vendor>/<your-connection>.");
            return;
        }
        context.Items[typeof(DevReplayed)] = new DevReplayed(DevReplay.Parse(marked.ToString())!.Value.Fixture);
        await next(context);
    }

    private static async Task<(int Status, string Message)?> Refusal(HttpContext context, string marked, string token, TimeProvider time)
    {
        const string Unproven = "A replay's mark that isn't this run's collector's, for this Host, path and body: nothing ran. Fix: replay with dotnet levee dev inbound, from the checkout dev runs in.";
        var request = context.Request;
        if (DevReplay.Parse(marked) is not { } mark)
        {
            return (StatusCodes.Status401Unauthorized, Unproven);
        }
        var now = time.GetUtcNow();
        if (Math.Abs(now.ToUnixTimeSeconds() - mark.Seconds) > DevReplay.Window.TotalSeconds)
        {
            return (StatusCodes.Status401Unauthorized, Unproven);
        }
        byte[] body;
        try
        {
            body = await LeveeRawBody.ReadAsync(request, DevReplay.MaxBody, context.RequestAborted);
        }
        catch (BadHttpRequestException e)
        {
            return (e.StatusCode, e.Message);
        }
        var names = request.Headers[DevReplay.FixtureHeaders].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!mark.Fixture && names.Length > 0)
        {
            return (StatusCodes.Status401Unauthorized, Unproven);
        }
        var headers = names.Select(n => new KeyValuePair<string, string>(n, request.Headers[n].ToString()));
        var expected = DevReplay.Mac(token, mark.Seconds, mark.Nonce, request.Host.Value ?? "", request.GetEncodedPathAndQuery(), mark.Fixture ? "fixture" : "signed", body, headers);
        if (!DevReplay.Same(expected, mark.Mac))
        {
            return (StatusCodes.Status401Unauthorized, Unproven);
        }
        foreach (var old in Seen.Where(s => now - s.Value > 2 * DevReplay.Window))
        {
            Seen.TryRemove(old.Key, out _);
        }
        return Seen.TryAdd(mark.Nonce, now) ? null : (StatusCodes.Status401Unauthorized, Unproven);
    }

    private static Task Answer(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { message }, context.RequestAborted);
    }
}
