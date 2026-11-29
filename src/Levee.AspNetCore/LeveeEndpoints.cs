using System.Net.ServerSentEvents;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.AspNetCore;

/// <summary>An operation as a client sees it: its contract, the JSON Schemas of its input and result, and the app's metadata.</summary>
/// <param name="Streams">A subscription: <c>GET {prefix}/{name}/events?input={json}</c> streams its items as server-sent events; <see cref="Result"/> is one item.</param>
/// <param name="Errors">The codes it fails with besides Levee's own (<see cref="LeveeErrors"/>).</param>
/// <param name="Effects">Each effect it declares, camel cased and joined by commas (<c>write, external</c>).</param>
/// <param name="Refusals">The codes the access policy and admissions may refuse it with, the same for every operation.</param>
internal sealed record OperationView(string Name, string Summary, string Access, [property: System.Text.Json.Serialization.JsonConverter(typeof(EffectsJson))] Effects Effects,
    Idempotency Idempotency, bool ReadOnly, bool Streams,
    JsonNode Input, JsonNode Result, IReadOnlyList<string> Errors, IReadOnlyList<string> Refusals, IReadOnlyDictionary<string, JsonObject> Metadata);

public static class LeveeEndpointRouteBuilderExtensions
{
    /// <summary>
    /// <c>GET {prefix}</c> lists the catalog; <c>POST {prefix}/{name}</c> runs an operation with the body as its input. A write
    /// sent again with the same <c>Idempotency-Key</c> header answers the result it committed. One that failed rolled back and
    /// kept no key, so a retry runs it again: what it did outside the platform (<see cref="Effects.External"/>) is harmless to
    /// repeat, as it declares (<see cref="Idempotency.Idempotent"/>, LEVEE105).
    /// Both need a caller: <paramref name="principal"/> is the host's authentication, who the request runs as, or null for no one.
    /// Internal operations are neither listed nor run.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by the principal's delegate, not by the optional prefix.")]
    public static RouteGroupBuilder MapLeveeOperations(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal?>> principal,
        string prefix = "/ops")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(principal);
        var group = endpoints.MapGroup(prefix);
        group.AddEndpointFilter(Requests.ObserveAsync);
        // The host's own lookup failing (an identity store timing out) is answered as a problem, like every failure.
        async Task<(Principal? Caller, Error? Failure)> Identify(HttpContext http)
        {
            try
            {
                var caller = await principal(http);
                Requests.Identified(http, caller);
                return caller is not null ? (caller, null) : (null, Error.Unauthenticated("Sign in first."));
            }
            catch (Exception e) when (!http.RequestAborted.IsCancellationRequested)
            {
                RecheckFailed(http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Levee.AspNetCore"), e, http.Request.Path);
                return (null, Error.Unavailable(LeveeErrors.CallerUnconfirmed, "The caller couldn't be confirmed: try again."));
            }
        }
        group.MapGet("", async (HttpContext http, Dispatcher dispatcher, LeveeOptions options) => await Identify(http) is { Failure: { } failure }
            ? Fail(failure, http, options)
            : Results.Json(dispatcher.Catalog.All.Where(d => !d.Internal).Select(d => View(d, dispatcher.Catalog.Refusals, LeveeJson.Options)), LeveeJson.Options));
        group.MapPost("{name}", async (string name, HttpContext http, Dispatcher dispatcher, LeveeOptions options) =>
        {
            var identified = await Identify(http);
            if (identified.Caller is not { } caller)
            {
                return Fail(identified.Failure!, http, options);
            }
            // Buffered, so an empty body is no input however it was sent (no Content-Length, chunked).
            using var body = new MemoryStream();
            await http.Request.Body.CopyToAsync(body, http.RequestAborted);
            JsonElement input = default;
            if (body.Length > 0)
            {
                body.Position = 0;
                try
                {
                    input = await JsonSerializer.DeserializeAsync<JsonElement>(body, LeveeJson.Options, http.RequestAborted);
                }
                catch (JsonException e)
                {
                    return Fail(Error.InvalidInput(e), http, options);
                }
            }
            // Sent twice is a key, as an empty one is: the dispatcher refuses either rather than guessing which was meant.
            var key = http.Request.Headers["Idempotency-Key"] is { Count: > 0 } sent ? (sent.Count == 1 ? sent[0] ?? "" : "") : null;
            var result = await dispatcher.SendFromClientAsync(Entry.Http, name, input, caller, key, http.RequestAborted);
            return result.IsSuccess ? Results.Json(result.Value, LeveeJson.Options) : Fail(result.Error, http, options);
        });
        group.MapGet("{name}/events", async (string name, string? input, HttpContext http, Dispatcher dispatcher, LeveeOptions options) =>
        {
            var identified = await Identify(http);
            if (identified.Caller is not { } caller)
            {
                return Fail(identified.Failure!, http, options);
            }
            JsonElement parsed = default;
            if (!string.IsNullOrEmpty(input))
            {
                try
                {
                    // As a call's body is read: by the app's own wire options.
                    parsed = JsonSerializer.Deserialize<JsonElement>(input, LeveeJson.Options);
                }
                catch (JsonException e)
                {
                    return Fail(Error.InvalidInput(e), http, options);
                }
            }
            var opened = await dispatcher.OpenFromClientAsync(Entry.Http, name, parsed, caller, http.RequestAborted);
            if (!opened.IsSuccess)
            {
                return Fail(opened.Error, http, options);
            }
            // The dispatcher remembers who the stream opened for and where; each recheck asks about that same stream.
            async Task<Error?> StillAllowed(CancellationToken ct)
            {
                Principal? now;
                try
                {
                    now = await principal(http);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    // The host's own lookup failing ends the stream with a problem, as any failure does, not a broken response.
                    RecheckFailed(http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Levee.AspNetCore"), e, name);
                    return Error.Unavailable(LeveeErrors.CallerUnconfirmed, "The caller couldn't be confirmed: open the stream again.");
                }
                return await dispatcher.RecheckAsync(opened.Value, now, ct);
            }
            return TypedResults.ServerSentEvents(Events(opened.Value.Items, http, options, StillAllowed, http.RequestAborted));
        });
        return group;
    }

    /// <summary>As the other overload, for a host whose authentication needs no I/O.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by the principal's delegate, not by the optional prefix.")]
    public static RouteGroupBuilder MapLeveeOperations(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> principal, string prefix = "/ops")
    {
        ArgumentNullException.ThrowIfNull(principal);
        return endpoints.MapLeveeOperations(http => ValueTask.FromResult(principal(http)), prefix);
    }

    /// <summary>
    /// Each item as a message. Between items, a <c>keepalive</c> event every <see cref="LeveeOptions.SubscriptionKeepAlive"/>, and
    /// every <see cref="LeveeOptions.SubscriptionRecheck"/> the caller checked again. A failure, the handler's or a caller no
    /// longer allowed, is one last <c>error</c> event holding its problem, since the status is long sent.
    /// </summary>
    private static async IAsyncEnumerable<SseItem<string>> Events(IAsyncEnumerable<JsonElement> items, HttpContext http, LeveeOptions options,
        Func<CancellationToken, Task<Error?>> stillAllowed, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        // The pump stops with the stream, however it ends (a failed recheck, a client gone), and is awaited, so the handler's
        // own finally runs and its scope is released.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var channel = System.Threading.Channels.Channel.CreateBounded<SseItem<string>>(16);
        var pump = Task.Run(async () =>
        {
            try
            {
                await foreach (var item in items.WithCancellation(stop.Token))
                {
                    await channel.Writer.WriteAsync(new SseItem<string>(item.GetRawText()), stop.Token);
                }
            }
            catch (OperationFailedException f)
            {
                // Waits for room behind what the reader hasn't taken yet: the error is the stream's last word, never dropped.
                try
                {
                    await channel.Writer.WriteAsync(Failure(f.Error, http, options), stop.Token);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
            finally
            {
                channel.Writer.TryComplete();
            }
        }, CancellationToken.None);

        try
        {
            // Something now, so the status and headers go out as the stream opens, not with the first item.
            yield return new SseItem<string>("", "keepalive");
            var recheckAt = DateTimeOffset.UtcNow + options.SubscriptionRecheck;
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(options.SubscriptionKeepAlive < options.SubscriptionRecheck ? options.SubscriptionKeepAlive : options.SubscriptionRecheck);
                bool more;
                var timedOut = false;
                try
                {
                    more = await channel.Reader.WaitToReadAsync(idle.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    more = true;
                    timedOut = true;
                }
                if (!more)
                {
                    yield break;
                }
                // Up to the recheck's deadline: a producer that keeps the channel full mustn't put the recheck off.
                while (DateTimeOffset.UtcNow < recheckAt && channel.Reader.TryRead(out var next))
                {
                    yield return next;
                    if (next.EventType == "error")
                    {
                        yield break;
                    }
                }
                if (DateTimeOffset.UtcNow >= recheckAt)
                {
                    recheckAt = DateTimeOffset.UtcNow + options.SubscriptionRecheck;
                    if (await stillAllowed(ct) is { } denied)
                    {
                        yield return Failure(denied, http, options);
                        yield break;
                    }
                }
                if (timedOut)
                {
                    yield return new SseItem<string>("", "keepalive");
                }
            }
        }
        finally
        {
            await stop.CancelAsync();
            await pump;
        }
    }

    private static readonly Action<ILogger, string, Exception?> RecheckFailedMessage =
        LoggerMessage.Define<string>(LogLevel.Warning, new(1, "RecheckFailed"), "Confirming {Operation}'s caller as its stream was rechecked failed");

    private static void RecheckFailed(ILogger? log, Exception e, string operation)
    {
        if (log is not null)
        {
            RecheckFailedMessage(log, operation, e);
        }
    }

    private static SseItem<string> Failure(Error error, HttpContext http, LeveeOptions options) =>
        new(JsonSerializer.Serialize(Problem(error, http), LeveeJson.Options), "error");

    private static OperationView View(OperationDescriptor d, IReadOnlyList<string> refusals, JsonSerializerOptions json) => new(
        d.Name, d.Summary, d.Access, d.Effects, d.Idempotency, d.ReadOnly, d.Streams,
        LeveeJson.Schema(d.InputType, json), LeveeJson.Schema(d.ResultType, json, d.ResultNullable), d.Errors, refusals,
        d.Metadata.ToDictionary(m => m.GetType().Name.EndsWith("Attribute", StringComparison.Ordinal) ? m.GetType().Name[..^"Attribute".Length] : m.GetType().Name, m => Values(m, json)));

    private static JsonObject Values(Attribute metadata, JsonSerializerOptions json)
    {
        var values = new JsonObject();
        foreach (var p in metadata.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != nameof(Attribute.TypeId)))
        {
            values[json.PropertyNamingPolicy?.ConvertName(p.Name) ?? p.Name] = JsonSerializer.SerializeToNode(p.GetValue(metadata), p.PropertyType, json);
        }
        return values;
    }

    private static IResult Fail(Error error, HttpContext http, LeveeOptions options) => LeveeProblems.Result(error, http, LeveeJson.Options);

    private static ProblemView Problem(Error error, HttpContext http) => LeveeProblems.Problem(error, http);
}

/// <summary>
/// An <see cref="Error"/> as HTTP, the same for every projection: <see cref="LeveeEndpointRouteBuilderExtensions.MapLeveeOperations(IEndpointRouteBuilder, Func{HttpContext, ValueTask{Principal?}}, string)"/>
/// and an app's own (typed REST routes, a webhook) alike.
/// </summary>
[Brief("A public API of the app's own design (routes, versions)",
    Shape = "A Projection project: routes mapped onto operations sent through the Dispatcher, failing through LeveeProblems, the caller a delegate the Host or Composition supplies (MapX(http => ...)).",
    Index = "a Projection project's routes onto the `Dispatcher`, failing through `LeveeProblems`",
    Doc = "README.md#Roles")]
public static class LeveeProblems
{
    public static int Status(ErrorKind kind) => ProblemView.StatusOf(kind);

    /// <summary>The problem body, its trace the error's or else the request's.</summary>
    public static ProblemView Problem(Error error, HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(http);
        return ProblemView.From(error, System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? http.TraceIdentifier);
    }

    /// <summary>The response: <c>application/problem+json</c>, with <c>Retry-After</c> when the error carries a wait.</summary>
    public static IResult Result(Error error, HttpContext http, JsonSerializerOptions? json = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(http);
        if (error.RetryAfter is { } after)
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(after.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        var problem = Problem(error, http);
        return Results.Json(problem, json ?? LeveeJson.Options, "application/problem+json", problem.Status);
    }
}

/// <summary>
/// An operation's effects as the catalog shows them: a set, each camel cased and joined by commas. A contract's enum is held to
/// one name on the wire; Levee's own flags aren't a contract's.
/// </summary>
internal sealed class EffectsJson : System.Text.Json.Serialization.JsonConverter<Effects>
{
    private static readonly Effects[] Each = [Effects.Read, Effects.Write, Effects.External];

    public override Effects Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("The catalog's effects are only written.");

    public override void Write(Utf8JsonWriter writer, Effects value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value == Effects.None
            ? "none"
            : string.Join(", ", Each.Where(e => value.HasFlag(e)).Select(e => JsonNamingPolicy.CamelCase.ConvertName(e.ToString()))));
}

/// <summary>
/// Each request to Levee's endpoints as an observed product event, once its response is complete: its route template (never
/// the path, which carries what a caller sent), method and status, and who sent it when they were identified.
/// </summary>
internal static class Requests
{
    private static readonly object CallerKey = new();

    public static void Identified(HttpContext http, Principal? caller) => http.Items[CallerKey] = caller;

    public static async ValueTask<object?> ObserveAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.RequestServices.GetService<Dispatcher>()?.Events is not { } events)
        {
            return await next(context);
        }
        var time = http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        var at = time.GetUtcNow();
        var started = time.GetTimestamp();
        var trace = System.Diagnostics.Activity.Current?.TraceId.ToHexString();
        http.Response.OnCompleted(() =>
        {
            var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "";
            var caller = http.Items.TryGetValue(CallerKey, out var identified) ? identified as Principal : null;
            var status = http.Response.StatusCode;
            events.Publish(new ProductEvent
            {
                EventId = ObservedEvents.NewId(),
                Source = EventFacts.Observed,
                Kind = "http",
                Event = $"{http.Request.Method} {route}",
                At = at,
                Subject = caller?.Subject,
                SubjectKind = caller is null ? null : EventFacts.Name(caller.Kind),
                Credential = caller?.Credential,
                Entry = EventFacts.Name(Entry.Http),
                Outcome = status switch { < 400 => "ok", < 500 => "refused", _ => "failed" },
                TraceId = trace,
                DurationMs = time.GetElapsedTime(started).TotalMilliseconds,
                Http = new ProductEventHttp(route, http.Request.Method, status),
                AppVersion = events.AppVersion,
            });
            return Task.CompletedTask;
        });
        return await next(context);
    }
}
