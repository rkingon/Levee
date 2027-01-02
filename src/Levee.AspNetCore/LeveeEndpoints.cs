using System.Net.ServerSentEvents;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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

[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = "No Levee.Identity: each web builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration), Identity:Authority the provider's; the Host AddJwtBearer with MapInboundClaims = false; MapLeveeOperations' delegate makes the Principal. Never an app credential table, hand-hashed token, credential-checking operation or web-written cookie.",
    Index = "an external provider: `AddLeveeSignIn` in a web, `AddJwtBearer` in the Host",
    Doc = "docs/sign-in.md#An external provider")]
public static class LeveeEndpointRouteBuilderExtensions
{
    /// <summary>
    /// <c>GET {Operations}</c> lists the catalog, as the access policy and the admissions list it to the caller
    /// (<see cref="IAccessPolicy.ListsAsync"/>, <see cref="IAdmission.ListsAsync"/>);
    /// <c>GET {Operations}/catalog</c> answers the same operations as the published catalog has them, every type they reach
    /// included, which <c>dotnet levee connect</c> writes another platform's client from;
    /// <c>POST {Operations}/{name}</c> runs an operation with the body as its input. A write sent again with the same
    /// <c>Idempotency-Key</c> header answers the result it committed. One that failed rolled back and kept no key, so a retry
    /// runs it again: what it did outside the platform (<see cref="Effects.External"/>) is harmless to repeat, as it declares
    /// (<see cref="Idempotency.Idempotent"/>, LEVEE105).
    /// Both need a caller: <paramref name="principal"/> is the host's authentication, who the request runs as, or null for no one.
    /// Internal operations are neither listed nor run. <c>{Operations}</c> is where the app composes it,
    /// <c>AddLeveeOperations(configuration, o => o.Paths.Operations = "/ops")</c> (<see cref="LeveePaths.Operations"/>).
    /// </summary>
    public static RouteGroupBuilder MapLeveeOperations(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal?>> principal)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(principal);
        var group = endpoints.MapGroup(HostPaths.Checked(endpoints).Operations);
        HostPaths.CheckedOnceStarted(endpoints, nameof(MapLeveeOperations));
        // Its positions are sealed under the key ring: with none, its streams are read whole as they open, and the Host is told.
        if (endpoints.ServiceProvider.GetService<IDataProtectionProvider>() is null
            && endpoints.ServiceProvider.GetService<OperationCatalog>()?.All.FirstOrDefault(d => d.Streams && !d.Internal && d.ResumableHandler is { } handler
                && endpoints.ServiceProvider.GetService<IServiceProviderIsService>()?.IsService(handler) == true) is { } resumes
            && endpoints.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("Levee.AspNetCore") is { } log)
        {
            UnsealedMessage(log, resumes.Name, null);
        }
        var ringsTold = 0;
        // The keys of this Host's own ring a position was found sealed under: its ring is read once for each, not on every reset.
        var ringKeys = new System.Collections.Concurrent.ConcurrentDictionary<Guid, byte>();
        var route = HostPaths.Route(nameof(LeveePaths.Operations));
        var operations = HostPaths.Route(nameof(LeveePaths.Operations), Named(streams: false));
        var subscriptions = HostPaths.Route(nameof(LeveePaths.Operations), Named(streams: true));
        Task<(Principal? Caller, Error? Failure)> Identify(HttpContext http) => IdentifyAsync(http, principal);
        // What the policy and the admissions list to the caller, at the place the request names: every projection of the catalog's.
        async Task<IResult> Listed(HttpContext http, Dispatcher dispatcher, LeveeOptions options, Func<IReadOnlyList<OperationDescriptor>, IResult> project)
        {
            // What the policy lists is this caller's, and so is why it's refused: a shared cache mustn't answer either to another.
            CallersOwn(http);
            var identified = await Identify(http);
            if (identified.Caller is not { } caller)
            {
                return Fail(identified.Failure!, http, options);
            }
            var place = Place(http.Request.Query);
            if (!place.IsSuccess)
            {
                return Fail(place.Error, http, options);
            }
            var assistant = Assistant(http, caller);
            if (assistant.Refused is { } unsigned)
            {
                return Fail(unsigned, http, options);
            }
            // An assistant binds its place itself: a caller whose place is no membership or credential of theirs (staff, an
            // app's own record) is listed as they always are.
            var at = assistant.Asked && caller is not (IMemberPrincipal or IScopedPrincipal or IParentScopedPrincipal) ? null : place.Value;
            var listed = await dispatcher.ListedAsync(caller, dispatcher.Catalog.All.Where(d => !d.Internal), http.RequestAborted, at);
            return listed.IsSuccess ? project(listed.Value) : Fail(listed.Error, http, options);
        }
        group.MapGet("", (HttpContext http, Dispatcher dispatcher, LeveeOptions options) => Listed(http, dispatcher, options,
            listed => Results.Json(listed.Select(d => View(d, dispatcher.Catalog.Refusals, LeveeJson.Options)), LeveeJson.Options))).WithMetadata(route);
        group.MapGet("catalog", (HttpContext http, Dispatcher dispatcher, LeveeOptions options) => Listed(http, dispatcher, options,
            listed => Results.Text(PublishedCatalog.Of(listed, dispatcher.Catalog.Refusals).ToJsonString(LeveeJson.Options), "application/json"))).WithMetadata(route);
        group.MapPost("{name}", async (string name, HttpContext http, Dispatcher dispatcher, LeveeOptions options) =>
        {
            var identified = await IdentifySelectedAsync(http, principal);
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
            var assistant = Assistant(http, caller);
            if (assistant.Refused is { } unsigned)
            {
                return Fail(unsigned, http, options);
            }
            var result = await dispatcher.SendFromClientAsync(Entry.Http, name, input, caller, IdempotencyKey(http),
                Arrival(http) with { Person = ProvenPerson(http, identified.Selection, caller) }, http.RequestAborted);
            return result.IsSuccess ? Results.Json(result.Value, LeveeJson.Options) : Fail(result.Error, http, options);
        }).WithMetadata(operations);
        group.MapGet("{name}/events", async (string name, string? input, HttpContext http, Dispatcher dispatcher, LeveeOptions options) =>
        {
            // The stream's whole life ends as its host stops as well as with its request: Kestrel waits out open requests as it
            // stops, and a stream never finishes on its own. It's the request's own token, so the host's lookups of who the
            // stream is for, as it opens and at every recheck, end with it too.
            var aborted = http.RequestAborted;
            var ending = CancellationTokenSource.CreateLinkedTokenSource(aborted,
                http.RequestServices.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None);
            http.Response.RegisterForDispose(ending);
            http.RequestAborted = ending.Token;
            (Principal? Caller, Error? Failure, EvidenceSelection? Selection) identified;
            try
            {
                identified = await IdentifySelectedAsync(http, principal);
            }
            catch (OperationCanceledException) when (ending.IsCancellationRequested && !aborted.IsCancellationRequested)
            {
                return Fail(Stopping, http, options);
            }
            if (identified.Caller is not { } caller)
            {
                return Fail(identified.Failure!, http, options);
            }
            // What the stream opens with is what it asks again, taken as it opens: the credential its caller was made of (a key, a
            // held token), which a delegate's stream, member's or staff's, doesn't open without.
            var selection = identified.Selection;
            var credential = selection is { Outcome: SelectionOutcome.Proven } ? selection.Capture?.Credential : null;
            // The app's own authentication, or a Host with none of Levee's schemes: a staff delegate's record carries what it asks
            // again, as its mapping bound it, and anything else asks nothing of Levee's.
            var staffBound = caller is IStaffDelegatePrincipal || StaffDelegation.Of(caller) is not null;
            var held = credential is null ? staffBound ? StaffDelegation.RecheckOf(caller) : http.Features.Get<IRecheckedCredential>() : credential.Recheck;
            var delegated = credential is null ? staffBound : credential.Kind is Caller.Delegate or Caller.ParentDelegate or Caller.StaffDelegate;
            if (delegated && held is null)
            {
                return Fail(Error.Unauthenticated("The credential the stream would open with can't be asked again."), http, options);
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
            Result<OpenedSubscription> opened;
            try
            {
                opened = await dispatcher.OpenFromClientAsync(Entry.Http, name, parsed, caller, ending.Token, Arrival(http));
            }
            catch (OperationCanceledException) when (ending.IsCancellationRequested && !aborted.IsCancellationRequested)
            {
                return Fail(Stopping, http, options);
            }
            if (!opened.IsSuccess)
            {
                return Fail(opened.Error, http, options);
            }
            // The dispatcher remembers who the stream opened for and where; each recheck asks about that same stream.
            async Task<Error?> StillAllowed(CancellationToken ct)
            {
                Principal? now;
                var hold = CredentialHold.Holds;
                try
                {
                    // A key revoked or expired since the stream opened ends it; the request's own claims would never say so.
                    if (held is not null)
                    {
                        hold = await held.HoldsAsync(ct);
                    }
                    if (hold == CredentialHold.Gone)
                    {
                        return Error.Unauthenticated("The credential the stream opened with no longer holds.");
                    }
                    now = await MapAsync(http, selection, principal);
                }
                catch (BlankSubjectException e)
                {
                    return Refused(http, e);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    // The host's own lookup failing ends the stream with a problem, as any failure does, not a broken response.
                    RecheckFailed(http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Levee.AspNetCore"), e, name);
                    return Error.Unavailable(LeveeErrors.CallerUnconfirmed, "The caller couldn't be confirmed: open the stream again.");
                }
                // Access lost outranks a token expired: opened again, the stream would only be refused.
                return await dispatcher.RecheckAsync(opened.Value, now, ct) ?? (hold == CredentialHold.Expired
                    ? Error.Unavailable(LeveeErrors.CredentialExpired, "The token the stream opened with expired: open it again with a fresh one.")
                    : null);
            }
            // A resumable stream's positions are sealed for its reader, bound to this stream; one it sends back resumes it, or, not
            // holding, says first that it reads whole.
            Func<string, string?>? seal = null;
            var resetFirst = false;
            if (opened.Value.Resumes && http.RequestServices.GetService<IDataProtectionProvider>() is { } protection)
            {
                var positions = new StreamPositions(protection, options, http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System);
                var binding = Dispatcher.ResumeBinding(opened.Value, caller);
                seal = position => positions.Seal(binding, position);
                http.Response.Headers[SubscriptionResuming.Header] = "1";
                if (http.Request.Headers["Last-Event-ID"] is { Count: 1 } sent && sent[0] is { Length: > 0 } token)
                {
                    if (positions.Open(token, binding) is { } position)
                    {
                        opened.Value.ResumeAfter(position);
                    }
                    else
                    {
                        resetFirst = true;
                        // Once a Host: a fleet whose replicas each keep a ring reads every reconnect whole, and nothing else says so.
                        bool RingHolds(Guid key)
                        {
                            if (ringKeys.ContainsKey(key))
                            {
                                return true;
                            }
                            if (http.RequestServices.GetService<IKeyManager>() is not { } keys || !keys.GetAllKeys().Any(k => k.KeyId == key))
                            {
                                return false;
                            }
                            ringKeys.TryAdd(key, 0);
                            return true;
                        }
                        if (Volatile.Read(ref ringsTold) == 0 && positions.SealedElsewhere(token, RingHolds) && Interlocked.Exchange(ref ringsTold, 1) == 0
                            && http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Levee.AspNetCore") is { } log)
                        {
                            SealedElsewhereMessage(log, name, null);
                        }
                    }
                }
            }
            return new Streamed(TypedResults.ServerSentEvents(Events(opened.Value.Items, http, options, StillAllowed, seal, resetFirst, ending.Token)), aborted, ending.Token);
        }).WithMetadata(subscriptions);
        if (endpoints.ServiceProvider.GetService<DevHandoff>() is { } handoff)
        {
            // Mapped in the group so a grouped mapping has it, and anonymous so the app's conventions on the group don't hide it.
            group.MapMethods("", [DevReplay.HelloMethod], (string? c, HttpContext http) => c is not { Length: > 0 and <= 256 }
                    ? Results.BadRequest()
                    : Results.Json(new { proof = DevReplay.OperationsHello(handoff.Token, c, http.Request.Host.Value ?? "", (http.Request.PathBase + http.Request.Path).ToUriComponent()) }))
                .AllowAnonymous()
                .ExcludeFromDescription();
            // At the app's root, for a collector that doesn't know the path; mapped on the app alone, as a group's root is beneath its prefix.
            if (endpoints is IApplicationBuilder app && app.Properties.TryAdd(PathsMapped, true))
            {
                endpoints.MapMethods("/", [DevReplay.PathsMethod], (string? c, HttpContext http) =>
                    {
                        if (c is not { Length: > 0 and <= 256 })
                        {
                            return Results.BadRequest();
                        }
                        var paths = OperationsPaths(http.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints);
                        return Results.Json(new { paths, proof = DevReplay.OperationsPaths(handoff.Token, c, http.Request.Host.Value ?? "", paths) });
                    })
                    .AllowAnonymous()
                    .ExcludeFromDescription();
            }
        }
        return group;
    }

    private const string PathsMapped = "Levee.OperationsPaths";

    /// <summary>Where the operations' hellos are mapped, each a path of literals alone, so a collector can ask one of them.</summary>
    internal static IReadOnlyList<string> OperationsPaths(IEnumerable<Endpoint> endpoints) =>
        [.. endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(DevReplay.HelloMethod) == true && e.RoutePattern.Parameters.Count == 0)
            .Select(e => "/" + string.Join('/', e.RoutePattern.PathSegments.Select(s => string.Concat(s.Parts.OfType<Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart>().Select(l => l.Content)))))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Take(DevReplay.MostPaths)];

    private static Error Stopping => Error.Unavailable(LeveeErrors.Cancelled, "The host is stopping: open the stream again.");

    /// <summary>
    /// A stream written until <paramref name="ending"/>, which its writer writes and flushes with: its client gone or its host
    /// stopping as it writes ends it, rather than failing the request, which the server would log. The host stopping before its
    /// first byte, while its client is still there (<paramref name="aborted"/> isn't), it's answered as a stream still opening is.
    /// </summary>
    internal sealed class Streamed(IResult events, CancellationToken aborted, CancellationToken ending) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            try
            {
                await events.ExecuteAsync(httpContext);
            }
            catch (OperationCanceledException) when (ending.IsCancellationRequested)
            {
                if (!aborted.IsCancellationRequested && !httpContext.Response.HasStarted)
                {
                    await LeveeProblems.Result(Stopping, httpContext, LeveeJson.Options).ExecuteAsync(httpContext);
                }
            }
        }
    }

    /// <summary>Who the request runs as: the host's lookup failing (an identity store timing out) is answered as a problem, like every failure.</summary>
    internal static async Task<(Principal? Caller, Error? Failure)> IdentifyAsync(HttpContext http, Func<HttpContext, ValueTask<Principal?>> principal)
    {
        var (caller, failure, _) = await IdentifySelectedAsync(http, principal);
        return (caller, failure);
    }

    /// <summary>
    /// As <see cref="IdentifyAsync"/>, with the selection the caller was made of, which a stream maps again as it rechecks; none
    /// on a Host that registered none of Levee's schemes, whose mapping reads the request as it always has.
    /// </summary>
    internal static async Task<(Principal? Caller, Error? Failure, EvidenceSelection? Selection)> IdentifySelectedAsync(HttpContext http,
        Func<HttpContext, ValueTask<Principal?>> principal)
    {
        try
        {
            if (!CredentialMappings.Observed(http))
            {
                if (await CredentialRefusedAsync(http))
                {
                    return (null, Error.Unauthenticated("The credential presented isn't one the platform accepts."), null);
                }
                return await principal(http) is { } own ? (own, null, null)
                    : (null, Error.Unauthenticated(LeveeStaffCredential.Refused(http.User) ?? "Sign in first."), null);
            }
            var selection = await CredentialMappings.SelectAsync(http);
            if (selection.Stops)
            {
                return (null, Error.Unauthenticated(selection.Why!), selection);
            }
            return await MapAsync(http, selection, principal) is { } caller ? (caller, null, selection)
                : (null, Error.Unauthenticated(LeveeStaffCredential.Refused(selection.User()) ?? "Sign in first."), selection);
        }
        catch (BlankSubjectException e)
        {
            return (null, Refused(http, e), null);
        }
        // A body over its cap, or one the server couldn't read, is the request's fault, not the identity store's: the route answers it.
        catch (Exception e) when (e is not BadHttpRequestException && !http.RequestAborted.IsCancellationRequested)
        {
            RecheckFailed(http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Levee.AspNetCore"), e, http.Request.Path);
            return (null, Error.Unavailable(LeveeErrors.CallerUnconfirmed, "The caller couldn't be confirmed: try again."), null);
        }
    }

    /// <summary>The app's delegate run on a view of the request holding <paramref name="selection"/>'s user alone; on the request itself where there's none.</summary>
    internal static ValueTask<Principal?> MapAsync(HttpContext http, EvidenceSelection? selection, Func<HttpContext, ValueTask<Principal?>> principal) =>
        selection is null ? principal(http) : selection.Stops ? ValueTask.FromResult<Principal?>(null) : CredentialMappings.MapAsync(http, selection, principal);

    /// <summary>
    /// Whether the request presented a credential its default scheme refused (a key revoked or unknown, a token that doesn't
    /// verify): no one, answered 401, never the anonymous caller a request with none is. Asked of the scheme itself, since a
    /// failed authentication leaves the request's user anonymous; its result is the request's, so nothing is resolved twice.
    /// </summary>
    internal static async Task<bool> CredentialRefusedAsync(HttpContext http) =>
        http.RequestServices.GetService<IAuthenticationSchemeProvider>() is { } schemes
        && await schemes.GetDefaultAuthenticateSchemeAsync() is not null
        && (await http.AuthenticateAsync()).Failure is not null;

    /// <summary>The request's <c>Idempotency-Key</c>: sent twice is a key, as an empty one is, which the dispatcher refuses rather than guessing which was meant.</summary>
    internal static string? IdempotencyKey(HttpContext http) =>
        http.Request.Headers["Idempotency-Key"] is { Count: > 0 } sent ? (sent.Count == 1 ? sent[0] ?? "" : "") : null;

    /// <summary>
    /// Where a listing's request names it is: <c>?scope=</c> a partition's scope key, <c>?parent=</c> a parent's level, or neither;
    /// each at most once, never blank, never both.
    /// </summary>
    private static Result<ListingPlace?> Place(IQueryCollection query)
    {
        var (scope, parent) = (query["scope"], query["parent"]);
        if (scope.Count == 0 && parent.Count == 0)
        {
            return Result<ListingPlace?>.Success(null);
        }
        if (scope.Count + parent.Count > 1 || string.IsNullOrWhiteSpace(scope.Count == 1 ? scope[0] : parent[0]))
        {
            return Error.Validation(LeveeErrors.InvalidInput, "A listing names one place: ?scope= a partition's scope key, or ?parent= a parent, once and never blank.");
        }
        return scope.Count == 1 ? ListingPlace.InScope(scope[0]!) : ListingPlace.AtParent(parent[0]!);
    }

    /// <summary>
    /// Whether the request says an assistant sent it (<see cref="ReportedOrigin"/>): refused where it comes from no one, since an
    /// assistant acts for a signed-in person. Never trusted to grant: one with no membership or credential bound to the place is
    /// listed as they'd be without one, the assistant binding it apart.
    /// </summary>
    private static (bool Asked, Error? Refused) Assistant(HttpContext http, Principal caller) =>
        ReportedOrigin.Read(http.Request.Headers[ReportedOrigin.Header] is { Count: 1 } sent ? sent[0] : null) is null ? (false, null)
        : (true, caller is AnonymousPrincipal ? Error.Unauthenticated("An assistant acts for a signed-in person: sign in first.") : null);

    /// <summary>An answer that is this caller's: a shared cache mustn't give it to another. What the host already forbids (no-store) stands.</summary>
    internal static void CallersOwn(HttpContext http)
    {
        var cache = Microsoft.Net.Http.Headers.CacheControlHeaderValue.TryParse(http.Response.Headers.CacheControl.ToString(), out var set)
            ? set
            : new Microsoft.Net.Http.Headers.CacheControlHeaderValue();
        cache.Public = false;
        cache.SharedMaxAge = null;
        cache.Private = true;
        http.Response.Headers.CacheControl = cache.ToString();
    }

    /// <summary>
    /// The subject of the person's own token Levee validated, where <paramref name="caller"/> was mapped from exactly that and the
    /// request says nothing sent it for them (an assistant's <see cref="ReportedOrigin.Header"/>, whatever its value): the evidence
    /// an account's ending asks of the send it's handed to, never kept past it.
    /// </summary>
    internal static string? ProvenPerson(HttpContext http, EvidenceSelection? selection, Principal caller) =>
        selection is { Outcome: SelectionOutcome.Proven, Capture.Credential: { Kind: Caller.Person, Subject: var person } } && person == caller.Subject
            && !http.Request.Headers.ContainsKey(ReportedOrigin.Header) ? person : null;

    /// <summary>
    /// The route the request matched, as its template (never the path, which carries what the caller sent), and its method;
    /// and the page and element a web says it came from, and what it says sent it, kept only when well-formed and never trusted:
    /// the client asserts them.
    /// </summary>
    internal static HttpArrival Arrival(HttpContext http) =>
        new((http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "", http.Request.Method)
        {
            Ui = http.Request.Headers[UiFacts.Header] is { Count: 1 } sent ? UiFacts.Read(sent[0]) : null,
            Origin = http.Request.Headers[ReportedOrigin.Header] is { Count: 1 } origin ? ReportedOrigin.Read(origin[0]) : null,
        };

    /// <summary>The names an operation's route is asked at: the catalog's operations, or its subscriptions, that a client reaches.</summary>
    private static Func<IServiceProvider, IEnumerable<IReadOnlyDictionary<string, string>>> Named(bool streams) => services =>
        services.GetService<OperationCatalog>()?.All.Where(d => !d.Internal && d.Streams == streams)
            .Select(d => (IReadOnlyDictionary<string, string>)new Dictionary<string, string> { ["name"] = d.Name }) ?? [];

    /// <summary>As the other overload, for a host whose authentication needs no I/O.</summary>
    public static RouteGroupBuilder MapLeveeOperations(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return endpoints.MapLeveeOperations(http => ValueTask.FromResult(principal(http)));
    }

    /// <summary>
    /// Each item as a message, and once, a <c>following</c> event where the handler has sent what is and follows what changes.
    /// Between items, a <c>keepalive</c> event every <see cref="LeveeOptions.SubscriptionKeepAlive"/>, and
    /// every <see cref="LeveeOptions.SubscriptionRecheck"/> the caller checked again. A failure, the handler's or a caller no
    /// longer allowed, is one last <c>error</c> event holding its problem, since the status is long sent; a handler whose
    /// stream ended on its own, one last <c>completed</c> event. <paramref name="ct"/>, its request ending or its host
    /// stopping, ends it with no last event.
    /// </summary>
    private static async IAsyncEnumerable<SseItem<string>> Events(IAsyncEnumerable<StreamEvent> items, HttpContext http, LeveeOptions options,
        Func<CancellationToken, Task<Error?>> stillAllowed, Func<string, string?>? seal, bool resetFirst,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        // The pump stops with the stream, however it ends (a failed recheck, a client gone, a host stopping), and is awaited,
        // so the handler's own finally runs and its scope is released.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var channel = System.Threading.Channels.Channel.CreateBounded<SseItem<string>>(16);
        var pump = Task.Run(async () =>
        {
            try
            {
                if (resetFirst)
                {
                    await channel.Writer.WriteAsync(Reset, stop.Token);
                }
                await foreach (var each in items.WithCancellation(stop.Token))
                {
                    // Positions that can't be sealed aren't handed out: the stream reads as one that doesn't resume.
                    if (each.Mark is not null && seal is null)
                    {
                        continue;
                    }
                    await channel.Writer.WriteAsync(each switch
                    {
                        { IsFollowing: true } => new SseItem<string>("", SubscriptionFollowing.Event),
                        { Mark: { Kind: StreamMarkKind.At } at } => new SseItem<string>(SubscriptionResuming.Position, SubscriptionResuming.Position)
                        {
                            // One that can't be sent whole is none: the reader forgets the one it held, rather than resume behind this.
                            EventId = seal?.Invoke(at.Position!) ?? "",
                        },
                        { Mark.Kind: StreamMarkKind.Resumed } => new SseItem<string>(SubscriptionResuming.Resumed, SubscriptionResuming.Resumed),
                        { Mark.Kind: StreamMarkKind.Reset } => Reset,
                        _ => new SseItem<string>(each.Item.GetRawText()),
                    }, stop.Token);
                }
                if (!stop.IsCancellationRequested)
                {
                    await channel.Writer.WriteAsync(new SseItem<string>("", SubscriptionCompleted.Event), stop.Token);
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
                catch (OperationCanceledException)
                {
                    yield break;
                }
                if (!more)
                {
                    yield break;
                }
                // Up to the recheck's deadline: a producer that keeps the channel full mustn't put the recheck off.
                while (DateTimeOffset.UtcNow < recheckAt && channel.Reader.TryRead(out var next))
                {
                    if (next.EventType == SubscriptionCompleted.Event)
                    {
                        // A stopping host ends its watches, which a handler reads as its stream ending: not done, however
                        // long ago it was queued.
                        if (!ct.IsCancellationRequested)
                        {
                            yield return next;
                        }
                        yield break;
                    }
                    yield return next;
                    if (next.EventType == "error")
                    {
                        yield break;
                    }
                }
                if (DateTimeOffset.UtcNow >= recheckAt)
                {
                    recheckAt = DateTimeOffset.UtcNow + options.SubscriptionRecheck;
                    Error? denied;
                    try
                    {
                        denied = await stillAllowed(ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        yield break;
                    }
                    if (denied is not null)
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

    /// <summary>A reset's event, its empty id clearing the position the reader held.</summary>
    private static SseItem<string> Reset => new(SubscriptionResuming.Reset, SubscriptionResuming.Reset) { EventId = "" };

    private static readonly Action<ILogger, string, Exception?> UnsealedMessage = LoggerMessage.Define<string>(LogLevel.Warning, new(3, "ResumeUnsealed"),
        "{Operation} resumes (IResumableSubscriptionHandler), and the Host has no Data Protection key ring to seal the positions its streams hand "
        + "out, so each is read whole as it opens. Fix: services.AddDataProtection().SetApplicationName(\"<your-app>\").PersistKeysTo...(...), one key "
        + "ring every replica shares, so a reader resumes on any of them.");

    private static readonly Action<ILogger, string, Exception?> SealedElsewhereMessage = LoggerMessage.Define<string>(LogLevel.Warning,
        new(4, "ResumeSealedElsewhere"),
        "A reader of {Operation} sent back a position sealed under a key this Host's Data Protection key ring doesn't hold, as a replica keeping a "
        + "ring of its own seals it, so it was read whole; every reader resuming on another replica is. Fix: one key ring every replica shares, "
        + "services.AddDataProtection().SetApplicationName(\"<your-app>\").PersistKeysTo...(...). Said once a Host.");

    private static readonly Action<ILogger, string, Exception?> RecheckFailedMessage =
        LoggerMessage.Define<string>(LogLevel.Warning, new(1, "RecheckFailed"), "Confirming {Operation}'s caller as its stream was rechecked failed");

    private static readonly Action<ILogger, string, Exception?> PrincipalRefusedMessage =
        LoggerMessage.Define<string>(LogLevel.Error, new(2, "PrincipalRefused"), "The Host's principal was refused; answered internal ({Trace})");

    /// <summary>The Host made a principal with a blank subject: its bug, logged with the fix, never the caller's to retry.</summary>
    private static Error Refused(HttpContext http, BlankSubjectException e)
    {
        var answer = BlankSubjectException.Answer(out var trace);
        if (http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Levee.AspNetCore") is { } log)
        {
            PrincipalRefusedMessage(log, trace, e);
        }
        return answer;
    }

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
        LeveeJson.Schema(d.InputType, json), LeveeJson.AnswerSchema(d.ResultType, json, d.ResultNulls), d.Errors, refusals,
        Metadata(d.Metadata, json));

    /// <summary>
    /// Each metadata attribute under a key of its own, every value an object as readers since the first release take it: its
    /// short name where no other type on the operation shares it, else its full name (its assembly-qualified one where two
    /// assemblies' types share that); a type used more than once is
    /// <c>key#1</c>, <c>key#2</c>, in the order it's declared; a key still taken (names another language allows) gains
    /// <c>~2</c>, <c>~3</c>.
    /// </summary>
    internal static Dictionary<string, JsonObject> Metadata(IReadOnlyList<Attribute> metadata, JsonSerializerOptions json)
    {
        var used = metadata.GroupBy(m => m.GetType()).Select(g => (Type: g.Key, Each: g.ToList())).ToList();
        var shared = used.GroupBy(u => Short(u.Type)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        // An attribute's type is always a closed, named one, so it has a full name.
        var sharedFull = used.GroupBy(u => u.Type.FullName!).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        bool Kept((Type Type, List<Attribute> Each) u) => u.Each.Count == 1 && !shared.Contains(Short(u.Type));
        // The keys every listing that answered before has: reserved first, so nothing placed after takes one.
        var taken = used.Where(Kept).Select(u => Short(u.Type)).ToHashSet(StringComparer.Ordinal);
        var written = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var u in used)
        {
            if (Kept(u))
            {
                written.Add(Short(u.Type), Values(u.Each[0], json));
                continue;
            }
            var name = !shared.Contains(Short(u.Type)) ? Short(u.Type)
                : sharedFull.Contains(u.Type.FullName!) ? u.Type.AssemblyQualifiedName! : u.Type.FullName!;
            for (var i = 0; i < u.Each.Count; i++)
            {
                var preferred = u.Each.Count == 1 ? name : $"{name}#{i + 1}";
                var key = preferred;
                for (var n = 2; !taken.Add(key); n++)
                {
                    key = $"{preferred}~{n}";
                }
                written.Add(key, Values(u.Each[i], json));
            }
        }
        return written;

        static string Short(Type type) => type.Name.EndsWith("Attribute", StringComparison.Ordinal) ? type.Name[..^"Attribute".Length] : type.Name;
    }

    private static JsonObject Values(Attribute metadata, JsonSerializerOptions json)
    {
        var values = new JsonObject();
        foreach (var p in metadata.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != nameof(Attribute.TypeId)))
        {
            values[json.PropertyNamingPolicy?.ConvertName(p.Name) ?? p.Name] = JsonSerializer.SerializeToNode(p.GetValue(metadata), p.PropertyType, MetadataJson);
        }
        return values;
    }

    private static readonly JsonSerializerOptions MetadataJson = new(LeveeJson.Options) { Converters = { new TypeByName() } };

    /// <summary>An attribute's type argument (<c>[Gated(typeof(BetaReports))]</c>'s flag), which JSON can't hold as itself: its full name.</summary>
    private sealed class TypeByName : System.Text.Json.Serialization.JsonConverter<Type>
    {
        public override bool CanConvert(Type typeToConvert) => typeof(Type).IsAssignableFrom(typeToConvert);

        public override Type Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, Type value, JsonSerializerOptions options) => writer.WriteStringValue(value.FullName ?? value.Name);
    }

    private static IResult Fail(Error error, HttpContext http, LeveeOptions options) => LeveeProblems.Result(error, http, LeveeJson.Options);

    private static ProblemView Problem(Error error, HttpContext http) => LeveeProblems.Problem(error, http);
}

/// <summary>
/// An <see cref="Error"/> as HTTP, the same for every projection: <see cref="LeveeEndpointRouteBuilderExtensions.MapLeveeOperations(IEndpointRouteBuilder, Func{HttpContext, ValueTask{Principal?}})"/>
/// and an app's own (typed REST routes, a webhook) alike.
/// </summary>
[Brief("A page reached by a link carrying its own token (a share link, an emailed receipt)",
    Shape = "A Projection route whose caller delegate (MapSharedNote(http => ...)) verifies the token, making an IScopedPrincipal naming that record, which the policy grants. Never an operation sent as a SystemPrincipal or AnonymousPrincipal, or the token in its input (LEVEE045).",
    Index = "a Projection route whose delegate makes the token a principal, never a `SystemPrincipal` and the token in the input",
    Doc = "docs/security.md#A link that carries its own token")]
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

    public override void Write(Utf8JsonWriter writer, Effects value, JsonSerializerOptions options) => writer.WriteStringValue(Name(value));

    public static string Name(Effects value) => value == Effects.None
        ? "none"
        : string.Join(", ", Each.Where(e => value.HasFlag(e)).Select(e => JsonNamingPolicy.CamelCase.ConvertName(e.ToString())));
}

