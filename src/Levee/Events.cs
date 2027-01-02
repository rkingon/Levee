using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Levee;

/// <summary>
/// One fact about the platform, as a drain receives it: an operation that committed, one that didn't, a stream opened or
/// closed, or an event the app declared. <see cref="Source"/> says how sure it is: <c>committed</c> facts
/// are read from the audit, written in the write's own transaction, so none is lost or invented, and each drain reads them
/// from a durable cursor; <c>observed</c> ones are held in the process's memory, so what overflows is counted (an
/// <c>events.dropped</c> event) while the process lives, and a crash loses the pending tail and its count. Redacted before it
/// leaves the process, as the audit is: a <see cref="SecretAttribute"/> value is <c>"[secret]"</c>, a
/// <see cref="PersonalAttribute"/> one <c>"[personal]"</c>. Delivered at least once: <see cref="EventId"/> is what a
/// receiver dedupes on.
/// </summary>
public sealed record ProductEvent
{
    /// <summary>The dedupe key: a committed operation's audit id, its <c>n</c>th declared event's <c>{id}:{n}</c>; a new one for an observed fact.</summary>
    public required string EventId { get; init; }

    /// <summary><c>committed</c> (read from the audit: complete) or <c>observed</c> (buffered in the process: best effort).</summary>
    public required string Source { get; init; }

    /// <summary>
    /// <c>operation</c>, <c>custom</c> (an event the app declared), <c>subscription.open</c>, <c>subscription.close</c>,
    /// <c>provider.attempt</c> (a vendor's send, <see cref="Provider"/>), <c>usage</c> (an adapter's report, <see cref="Usage"/>), or
    /// <c>events.dropped</c>.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// What it's called downstream: the operation's catalog name, or the name its <see cref="ProductEventAttribute"/> gives
    /// it; a declared event's name; a usage report's meter.
    /// </summary>
    public required string Event { get; init; }

    /// <summary>When: the time of a committed write's transaction, or an observed call's start.</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>The operation that ran (its catalog name), or that a declared event was tracked in.</summary>
    public string? Operation { get; init; }

    /// <summary>The scope it ran in; null at platform scope, in no scope, at a parent's level, or before it had one.</summary>
    public string? Scope { get; init; }

    /// <summary>
    /// The parent (an organization) a member's write at its level committed under, as the database pinned it and spells it;
    /// null for every other event, an observed call's included: an input's spelling of a parent isn't one its caller was held to.
    /// </summary>
    public string? Parent { get; init; }

    /// <summary>
    /// The holder it ran as inside its scope (<see cref="IHeldPrincipal"/>), opaque as the scope is: the app's own key
    /// (<c>agent:42</c>). Null where it held none, had no scope yet, reached every holder's rows, or was written before 0.17.0.
    /// </summary>
    public string? Holder { get; init; }

    /// <summary>The principal's subject: a surrogate id, never a person's name or address.</summary>
    public string? Subject { get; init; }

    /// <summary><c>user</c>, <c>anonymous</c>, <c>system</c> or <c>operator</c>, as the principal declares (<see cref="Principal.Kind"/>).</summary>
    public string? SubjectKind { get; init; }

    /// <summary>
    /// How the principal was established (<see cref="CredentialKind"/>): <c>none</c>, <c>session</c>, <c>api_key</c>,
    /// <c>token</c>. A job's is its enqueuer's.
    /// </summary>
    public string? Credential { get; init; }

    /// <summary>
    /// What dispatched it: <c>http</c>, <c>mcp</c>, <c>assistant</c> (Levee.Assistant's tools in a Host), <c>job</c>, <c>process</c>, <c>operation</c> (another's handler),
    /// <c>subscription</c> (a stream's handler), <c>check</c> (an access policy or admission), or <c>app</c> (the app's own code).
    /// </summary>
    public string? Entry { get; init; }

    /// <summary><c>ok</c>, <c>refused</c> (the platform said no), <c>failed</c> (a bug, or something unavailable: the store, a vendor) or <c>cancelled</c>.</summary>
    public string? Outcome { get; init; }

    /// <summary>The error's kind, lowercase, when it didn't end <c>ok</c>.</summary>
    public string? ErrorKind { get; init; }

    /// <summary>The error's code, when it didn't end <c>ok</c>: one the catalog declares.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>The operation's input, redacted.</summary>
    public JsonElement? Input { get; init; }

    /// <summary>What it answered, redacted: a committed write's, or a read's.</summary>
    public JsonElement? Result { get; init; }

    /// <summary>A declared event's own members, redacted; the count of an <c>events.dropped</c>.</summary>
    public JsonElement? Properties { get; init; }

    /// <summary>The aggregates a committed write saved.</summary>
    public IReadOnlyList<ProductEventAggregate> Aggregates { get; init; } = [];

    public string? TraceId { get; init; }

    /// <summary>How long an observed call took; null for a committed one, which the audit doesn't time.</summary>
    public double? DurationMs { get; init; }

    /// <summary>
    /// For an operation sent over Levee's own HTTP endpoints: the route template (never its path), method and status it was
    /// answered with, and what the caller says sent it. A request that never reached the dispatcher is no product event, only telemetry.
    /// </summary>
    public ProductEventHttp? Http { get; init; }

    /// <summary>The release that wrote it (<see cref="LeveeOptions.AppVersion"/>).</summary>
    public string? AppVersion { get; init; }

    /// <summary>
    /// For an operation a web sent through <c>Levee.Client</c>: the page and the element it came from, as the web says.
    /// Asserted by the client, so analytics alone: nothing authorizes, scopes or decides by it. Null when no web sent it, or
    /// what was sent wasn't well-formed.
    /// </summary>
    public ProductEventUi? Ui { get; init; }

    /// <summary>
    /// For a <c>provider.attempt</c>: a vendor's send, observed as each attempt ends, under the operation whose handler made
    /// it; or one a kept read saved. Null for every other kind.
    /// </summary>
    public ProductEventProvider? Provider { get; init; }

    /// <summary>
    /// For a <c>usage</c>: what an adapter reported of a declared meter (<see cref="IUsage"/>), under the call it was reported in.
    /// Null for every other kind.
    /// </summary>
    public ProductEventUsage? Usage { get; init; }

    /// <summary>The operation's input type, found by its catalog name: what <see cref="Is{T}"/> compares an operation's event by.</summary>
    internal Type? Declared { get; init; }

    /// <summary>
    /// Whether it's <typeparamref name="T"/>'s: an operation's event (its call, its stream's opening or close) or a declared
    /// event of that type. What a drain's predicate asks instead of comparing <see cref="Operation"/> or <see cref="Event"/> to
    /// a name, which would compile with a typo and miss a rename.
    /// </summary>
    public bool Is<T>()
        where T : class => EventFacts.Is(this, typeof(T));

    /// <summary>
    /// Whether a principal of <paramref name="kind"/> ran it (<see cref="SubjectKind.Operator"/>, the platform's own staff):
    /// what a drain's predicate asks, either way, instead of comparing <see cref="SubjectKind"/>'s text. An event no principal
    /// ran is by none.
    /// </summary>
    public bool By(Levee.SubjectKind kind) => SubjectKind == EventFacts.Name(kind);
}

/// <summary>Where a product event was read from.</summary>
public enum ProductEventSource
{
    /// <summary>The audit: written in the write's own transaction, complete and replayable.</summary>
    Committed,

    /// <summary>The process: buffered, best effort.</summary>
    Observed,
}

/// <summary>How the call a product event records ended.</summary>
public enum ProductEventOutcome
{
    Ok,
    Refused,
    Failed,
    Cancelled,
}

/// <summary>Where a drain starts reading the audit the first time it runs; after that, its cursor says.</summary>
public enum EventsFrom
{
    /// <summary>Every record the audit holds, the oldest first: a warehouse's backfill.</summary>
    Beginning,

    /// <summary>Only what commits from its first start: a receiver that acts on what it's sent must never be sent history.</summary>
    Now,
}

/// <summary>
/// What one drain takes, applied before anything is buffered or sent to it, so what it doesn't take costs it nothing. Each
/// selector narrows: operations and declared events by their type (<see cref="On{T}"/>), never a name, the source, the
/// outcome, and a predicate for the app's own conditions. A filter only narrows: every event is redacted before it's built,
/// so no drain sees what the audit doesn't keep.
/// </summary>
public sealed class DrainFilter
{
    private readonly List<Type> _types = [];
    private readonly HashSet<ProductEventOutcome> _outcomes = [];
    private readonly HashSet<string> _without = new(StringComparer.Ordinal);
    private readonly List<Func<ProductEvent, bool>> _where = [];
    private ProductEventSource? _source;

    /// <summary>
    /// Only <typeparamref name="T"/>'s events: an operation (its call and, for a subscription, its opening and close) or a
    /// <see cref="ProductEventAttribute"/> record. Several widen the selection to each.
    /// </summary>
    public DrainFilter On<T>()
        where T : class
    {
        _types.Add(typeof(T));
        return this;
    }

    /// <summary>Only what the audit holds: no observed event is built for this drain, nor buffered.</summary>
    public DrainFilter Committed()
    {
        _source = ProductEventSource.Committed;
        return this;
    }

    /// <summary>Only what's observed in the process.</summary>
    public DrainFilter Observed()
    {
        _source = ProductEventSource.Observed;
        return this;
    }

    /// <summary>Only calls that ended one of these ways.</summary>
    public DrainFilter Outcomes(params ProductEventOutcome[] outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        _outcomes.UnionWith(outcomes);
        return this;
    }

    /// <summary>
    /// Not what these kinds of subject did: <see cref="SubjectKind.Operator"/> leaves the platform's own operators (the
    /// company's staff, acting in a customer's scope) out of what the product's users did, as their principal declares
    /// them, never a flag of the app's own. An event no principal ran (an unauthenticated request's) is kept.
    /// </summary>
    public DrainFilter WithoutSubjects(params SubjectKind[] kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        _without.UnionWith(kinds.Select(EventFacts.Name));
        return this;
    }

    /// <summary>The app's own condition (a scope): ask <see cref="ProductEvent.Is{T}"/>, never a name.</summary>
    public DrainFilter Where(Func<ProductEvent, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        _where.Add(predicate);
        return this;
    }

    internal bool TakesObserved => _source != ProductEventSource.Committed;

    internal IReadOnlyList<Type> Types => _types;

    /// <summary>Whether this drain takes <paramref name="product"/>. What a drain loses is always its own to know.</summary>
    internal bool Takes(ProductEvent product) =>
        product.Kind == ObservedFacts.DroppedKind
        || ((_source is null || (_source == ProductEventSource.Committed) == (product.Source == EventFacts.Committed))
            && (_types.Count == 0 || _types.Any(t => EventFacts.Is(product, t)))
            && (_outcomes.Count == 0 || _outcomes.Any(o => EventFacts.Name(o) == product.Outcome))
            && (product.SubjectKind is null || !_without.Contains(product.SubjectKind))
            && _where.All(w => w(product)));

    /// <summary>
    /// Whether a committed write's audit record may hold an event this drain takes, known in memory as it commits: false only
    /// where a selector rules every one of its events out. A <see cref="Where"/> isn't asked, since what it reads (the
    /// record's aggregates, its id and time) is the database's to write.
    /// </summary>
    internal bool MayTakeCommitted(OperationDescriptor operation, IReadOnlyList<TrackedEvent> tracked, SubjectKind kind) =>
        TakesCommitted
        && !_without.Contains(EventFacts.Name(kind))
        && (EventFacts.EventOf(operation) is not null || tracked.Count > 0)
        && (_types.Count == 0 || _types.Any(t => (t == operation.InputType && EventFacts.EventOf(operation) is not null)
            || (EventFacts.Declared(t) && tracked.Any(e => e.Name == EventFacts.EventOf(t)))));

    /// <summary>Whether it may take a committed event at all: what the audit holds always ended ok.</summary>
    internal bool TakesCommitted => _source != ProductEventSource.Observed && (_outcomes.Count == 0 || _outcomes.Contains(ProductEventOutcome.Ok));
}

/// <summary>
/// An aggregate a committed write saved: its table, its id, and its version as the write found it (null when the write added
/// it) and left it (null when it removed it). Events aren't delivered in the order they committed: one aggregate's are put in
/// order by these, each write's <see cref="VersionFrom"/> the <see cref="VersionTo"/> of the one before it.
/// </summary>
/// <param name="Schema">The schema of the root's table.</param>
/// <param name="Table">The root's table.</param>
/// <param name="Id">The root's key, as stored.</param>
/// <param name="VersionFrom">Its version as the write found it; null when the write added it.</param>
/// <param name="VersionTo">Its version as the write left it; null when the write removed it.</param>
public sealed record ProductEventAggregate(string Schema, string Table, string Id, long? VersionFrom, long? VersionTo);

/// <summary>
/// Thrown by a drain that will never take some of a batch's events (a payload its receiver refuses, whatever it's sent):
/// those are recorded (<c>levee_event_rejected</c>), counted (<c>levee.events.rejected</c>) and skipped, and the rest is sent
/// again. A drain need not throw it for a refusal it's handed (an <see cref="OperationFailedException"/> whose error isn't
/// <see cref="Error.Transient"/>, an operation the policy refused): the batch is sent an event at a time, and the event refused
/// is rejected for it. Anything else a drain throws is transient: the batch is sent again, with backoff, until it's taken,
/// and nothing is skipped for it unless the drain caps its attempts (<c>DrainOptions.Attempts</c>).
/// </summary>
public sealed class ProductEventsRejectedException : Exception
{
    public ProductEventsRejectedException(IReadOnlyCollection<string> eventIds, string reason)
        : base(reason)
    {
        ArgumentNullException.ThrowIfNull(eventIds);
        EventIds = eventIds;
    }

    /// <summary>The <see cref="ProductEvent.EventId"/>s it will never take.</summary>
    public IReadOnlyCollection<string> EventIds { get; }
}

/// <summary>An operation's request: its route template (<c>/ops/{name}</c>, never the path a caller sent), method and status.</summary>
/// <param name="Route">The route template that answered.</param>
/// <param name="Method">The request's method.</param>
/// <param name="Status">The status it was answered with.</param>
public sealed record ProductEventHttp(string Route, string Method, int Status)
{
    /// <summary>
    /// What the caller says sent it, <c>assistant</c> where a Levee.Assistant tool did, or null. Asserted by the client, so it's
    /// analytics alone: nothing authorizes, scopes or decides by it.
    /// </summary>
    public string? Origin { get; init; }
}

/// <summary>
/// The web, the page and the element an operation was sent from, as the web that sent it says: the same facts in every app,
/// each a value a report groups by, never what the user sent. Asserted by the client, which may say anything, so it's
/// analytics alone: nothing authorizes, scopes or decides by it, and what isn't well-formed is dropped, never the call's failure.
/// </summary>
/// <param name="Route">The route template of the web's page (<c>/orders/{id}</c>), never its path or query, which carry what the user sent.</param>
/// <param name="TriggerId">The <c>id</c> of the element that sent the request (htmx's <c>HX-Trigger</c>), when it has one.</param>
/// <param name="TriggerName">The <c>name</c> of the element that sent the request (htmx's <c>HX-Trigger-Name</c>), when it has one.</param>
/// <param name="Web">The web that sent it, by its application name (<c>IHostEnvironment.ApplicationName</c>, its assembly's unless it's set: <c>Acme.Admin</c>), so an app's webs are told apart.</param>
public sealed record ProductEventUi(string Route, string? TriggerId, string? TriggerName, string? Web);

/// <summary>
/// A vendor's send, as a <c>provider.attempt</c> event records it: one attempt of it, or a send a kept read answered without
/// making (<c>saved</c>).
/// </summary>
/// <param name="Name">The provider, as <c>[Provider]</c> names it.</param>
/// <param name="Action">The action, as <c>[ProviderAction]</c> names it.</param>
/// <param name="Outcome">The class of the status the attempt was answered with (<c>2xx</c>, <c>4xx</c>, <c>5xx</c>), Levee's code for how it
/// failed unanswered (<c>provider.unavailable</c>), or <c>saved</c>.</param>
public sealed record ProductEventProvider(string Name, string Action, string Outcome)
{
    /// <summary>The call's id, every attempt's: a billed send's own id, as its record and the vendor's logs name it. Null for one saved.</summary>
    public string? Call { get; init; }

    /// <summary>Which attempt of its call it was, from 1; null for one saved.</summary>
    public int? Attempt { get; init; }

    /// <summary>The status it was answered with, when it was.</summary>
    public int? Status { get; init; }

    /// <summary>The connection its credential names; null for the provider's own.</summary>
    public string? Connection { get; init; }

    /// <summary>A tenant's endpoint's origin (its scheme, host and port), never its path; null for a provider's own address.</summary>
    public string? Origin { get; init; }

    /// <summary>For one saved, the billed send whose answer the kept read holds: that send's <see cref="Call"/>.</summary>
    public string? SavedFrom { get; init; }
}

/// <summary>A <c>usage</c> event's report: how much of which meter, in its unit.</summary>
/// <param name="Meter">The meter, as <see cref="MeterAttribute"/> names it.</param>
/// <param name="Unit">Its unit, as declared.</param>
/// <param name="Quantity">How much was reported.</param>
public sealed record ProductEventUsage(string Meter, string Unit, decimal Quantity)
{
    /// <summary>A recorded meter's report's id, as <see cref="IUsageRecords"/> reads it back; null for a meter observed alone.</summary>
    public Guid? Record { get; init; }
}

/// <summary>
/// The call whose handler sends to a vendor, as the dispatcher observed it: what a send's event says of who made it, held
/// where the handler runs.
/// </summary>
internal sealed record ProviderCaller(Principal Principal, WorkScope Scope, string Operation, Entry Entry, CredentialKind? Credential);

/// <summary>The route template and method an operation was sent by over HTTP: what its audit record and its event keep of the request.</summary>
internal sealed record HttpArrival(string Route, string Method)
{
    /// <summary>The page and element the request says it came from (<see cref="UiFacts.Header"/>), well-formed or null.</summary>
    public ProductEventUi? Ui { get; init; }

    /// <summary>What the request says sent it (<see cref="ReportedOrigin.Header"/>): one of <see cref="ReportedOrigin"/>'s, or null.</summary>
    public string? Origin { get; init; }

    /// <summary>
    /// The subject of the person's own token Levee's authentication validated for the request, the caller mapped from it: what an
    /// account's ending is asked by (<see cref="ICallerAccount"/>). Null for any other credential, or the app's own authentication.
    /// </summary>
    public string? Person { get; init; }

    /// <summary>The status Levee's endpoints answer it with: the problem's, or 200.</summary>
    public ProductEventHttp Answered(Error? error) => new(Route, Method, error is null ? 200 : ProblemView.StatusOf(error.Code, error.Kind)) { Origin = Origin };
}

/// <summary>
/// What a caller over HTTP says sent its call, beside the entry the Host assigns (<c>http</c>): a closed set, so the audit never
/// keeps the caller's free text, and anything else is dropped.
/// </summary>
internal static class ReportedOrigin
{
    public const string Header = "Levee-Origin";

    public const string Assistant = "assistant";

    public static string? Read(string? sent) => sent == Assistant ? Assistant : null;
}

/// <summary>
/// A <see cref="ProductEventUi"/> as it travels: the header a web's <c>Levee.Client</c> sends it in, and the audit's <c>ui</c>
/// column, one JSON object in both (<c>{"route":...,"trigger_id":...,"trigger_name":...,"web":...}</c>). Bounded and checked on
/// the way in and out: a route that isn't a template drops the whole, a trigger or a web that isn't a name drops that one.
/// </summary>
internal static class UiFacts
{
    public const string Header = "Levee-Ui";

    // Large enough for any page's template and a trigger's markup name; bounded so the header can't carry a payload.
    public const int MaxLength = 1024;
    public const int MaxRoute = 256;
    public const int MaxTrigger = 128;

    /// <summary>Each fact checked on its own: null when the route isn't a template, a trigger or the web dropped when it isn't a name.</summary>
    public static ProductEventUi? Of(string? route, string? triggerId, string? triggerName, string? web) =>
        IsRoute(route)
            ? new ProductEventUi(route!, IsTrigger(triggerId) ? triggerId : null, IsTrigger(triggerName) ? triggerName : null, IsWeb(web) ? web : null)
            : null;

    /// <summary>The facts as the header and the audit carry them: ASCII alone, since each fact is.</summary>
    public static string Write(ProductEventUi ui)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, ui);
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static void Write(Utf8JsonWriter writer, ProductEventUi ui)
    {
        writer.WriteStartObject();
        writer.WriteString("route", ui.Route);
        if (ui.TriggerId is { } id)
        {
            writer.WriteString("trigger_id", id);
        }
        if (ui.TriggerName is { } name)
        {
            writer.WriteString("trigger_name", name);
        }
        if (ui.Web is { } web)
        {
            writer.WriteString("web", web);
        }
        writer.WriteEndObject();
    }

    /// <summary>
    /// What a header or a stored column says, or null for anything that isn't the object <see cref="Write(ProductEventUi)"/>
    /// writes: too long, not JSON, nested past a member, or without a route. A member it doesn't know is ignored, so a later
    /// client's is too.
    /// </summary>
    public static ProductEventUi? Read(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength)
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object ? Of(Text(root, "route"), Text(root, "trigger_id"), Text(root, "trigger_name"), Text(root, "web")) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// A route template: printable ASCII without a space, its braces balanced, and nothing of a path's beyond them: no
    /// <c>%</c> (an escape), <c>#</c> (a fragment) or <c>?</c> outside a parameter (a query; <c>{id?}</c> is optional).
    /// </summary>
    public static bool IsRoute(string? route)
    {
        if (string.IsNullOrEmpty(route) || route.Length > MaxRoute)
        {
            return false;
        }
        var depth = 0;
        foreach (var c in route)
        {
            if (c is < '!' or > '~' or '%' or '#' || (c == '?' && depth == 0))
            {
                return false;
            }
            depth += c switch { '{' => 1, '}' => -1, _ => 0 };
            if (depth < 0)
            {
                return false;
            }
        }
        return depth == 0;
    }

    /// <summary>An element's id or name as markup gives it (<c>save</c>, <c>items[0].qty</c>): letters, digits and <c>-_.:[]</c>.</summary>
    public static bool IsTrigger(string? trigger) =>
        !string.IsNullOrEmpty(trigger) && trigger.Length <= MaxTrigger && trigger.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '[' or ']');

    /// <summary>An application's name as an assembly gives it (<c>Acme.Admin</c>): letters, digits and <c>-_.</c>, bounded as a trigger is.</summary>
    public static bool IsWeb(string? web) =>
        !string.IsNullOrEmpty(web) && web.Length <= MaxTrigger && web.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}

/// <summary>What a stream's close is told with, as its opening was observed.</summary>
internal sealed record StreamFacts(Entry Entry, string? TraceId, CredentialKind? Credential, HttpArrival? Http);

/// <summary>
/// One delivery to a drain. <see cref="Id"/> is stable across retries (the drain, the source, and the batch's first event),
/// so a drain that writes an object per batch keys it by <see cref="Id"/> and a retry after a crash overwrites it rather
/// than adding another. A retried batch may hold more than the one that failed (what committed past it since), never less
/// at its start, so the overwrite is a superset. A replay of rejected events is keyed by every event it holds
/// (<c>{drain}.{source}.replay.{first}.{hash}</c>): its retry holds exactly the same, and no other batch shares its key. A
/// batch sent an event at a time to find the one its drain fails on is keyed by that event (<c>{drain}.{source}.alone.{event}</c>),
/// so it never overwrites the whole batch's object, and may repeat events of a whole batch whose answer was lost.
/// </summary>
public sealed record EventBatch(string Drain, ProductEventSource Source, IReadOnlyList<ProductEvent> Events)
{
    public string Id => Replay
        ? $"{Key}.replay.{First}.{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', Events.Select(e => e.EventId)))))[..16]}"
        : Alone ? $"{Key}.alone.{First}"
        : $"{Key}.{First}";

    /// <summary>Whether it's the owner's replay of events the drain rejected, rather than a batch read past its cursor or buffered.</summary>
    internal bool Replay { get; init; }

    /// <summary>Whether it's one event of a failed batch, sent alone to find the one the drain fails on.</summary>
    internal bool Alone { get; init; }

    private string Key => $"{Drain}.{(Source == ProductEventSource.Committed ? "committed" : "observed")}";

    private string First => Events[0].EventId.Replace(':', '-');
}

/// <summary>
/// Where product events go: an object store, a vendor's API, a file. Delivered in batches, at least once: a batch that
/// throws is delivered again, so a receiver dedupes on <see cref="ProductEvent.EventId"/>, or keys what it writes by the
/// batch's <see cref="EventBatch.Id"/>. Not in commit order (see docs/events.md): an aggregate's own events are ordered by
/// their versions. Its committed and observed batches are delivered independently, so it may be called for both at once.
/// Levee knows nothing downstream (funnels, identity, consent): a drain only carries the facts.
/// </summary>
[Brief("Product analytics: what every caller did, without instrumenting each screen",
    Shape = "Levee.Events referenced from the project declaring the app's context, then in AddLeveeOperations: o.Events(e => e.Drain(\"warehouse\", EventsFrom.Beginning, sp => new MyDrain(...), d => { d.Login = \"drain\"; d.Filter.WithoutSubjects(SubjectKind.Operator); })), drained where the process adds Levee's jobs, and an IEventDrain: every operation an event. d.WakeOnCommit = true starts its run as a matching write commits, rather than at its next Interval. Staff out by that filter, never an app flag. A drain never retries an event itself: what it can never deliver it throws (a refusal, OperationFailedException, or ProductEventsRejectedException), rejected alone while the rest goes on; d.Attempts, only for a receiver deduping on event_id, caps a transient failure.",
    Index = "`o.Events(e => e.Drain(name, EventsFrom.Beginning, sp => drain, d => ...))` and an `IEventDrain`",
    Doc = "docs/events.md#Product analytics")]
public interface IEventDrain
{
    Task DeliverAsync(EventBatch batch, CancellationToken ct);
}

/// <summary>
/// On an operation: the name its events go by downstream (<c>[ProductEvent("Invoice Created")]</c>), or none at all
/// (<c>[ProductEvent(Ignore = true)]</c>, for a poll or a history read). An internal read is none unless it's marked: the
/// platform sends it itself (<c>[ProductEvent]</c> makes it an event). On a record in Contracts: an event of the app's
/// own, tracked from a handler with <see cref="OperationContext.Track{TEvent}"/>, named by its argument or its type. Either
/// way it's in the catalog, so <c>dotnet levee diff</c> holds a change to it as it holds an operation's (LEVEE119).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[OperationMetadata]
[Brief("A fact no operation says (a trial converted, a quota crossed)",
    Shape = "A [ProductEvent] record in Contracts, tracked from the handler, context.Track(new TrialConverted(...)), committing with the write. Only what no operation says: never one restating its operation (InvoiceIssued beside invoices.issue), a first, or a name and a bag of properties.",
    Index = "a `[ProductEvent]` record, `context.Track(...)`",
    Doc = "docs/events.md#A fact no operation says")]
public sealed class ProductEventAttribute : Attribute
{
    public ProductEventAttribute()
    {
    }

    /// <param name="name">What it's called downstream (<c>Invoice Created</c>): fixed, since reports are keyed by it.</param>
    public ProductEventAttribute(string name) => Name = name;

    public string? Name { get; }

    /// <summary>On an operation: it's no product event, observed or committed.</summary>
    public bool Ignore { get; set; }
}

/// <summary>
/// What dispatched a call: each of Levee's entry points names itself, and the dispatcher's internal sends take it, so a new
/// transport can't be written without saying what it is.
/// </summary>
internal enum Entry
{
    App,
    Http,
    Mcp,
    Assistant,
    Job,
    Process,
    Operation,
    Subscription,
    Check,
}

/// <summary>The words an event is written in: each a value downstream reports group by, so none is free text.</summary>
internal static class EventFacts
{
    public const string Committed = "committed";
    public const string Observed = "observed";

    /// <summary>The setting a drain's transaction says it reads by passes with: a mid-pass cursor refuses an update without it.</summary>
    public const string DrainPasses = "levee.drain_passes";

    public static string Name(Entry entry) => entry switch
    {
        Entry.Http => "http",
        Entry.Mcp => "mcp",
        Entry.Assistant => "assistant",
        Entry.Job => "job",
        Entry.Process => "process",
        Entry.Operation => "operation",
        Entry.Subscription => "subscription",
        Entry.Check => "check",
        _ => "app",
    };

    public static string? Name(CredentialKind? credential) => credential switch
    {
        null => null,
        CredentialKind.Session => "session",
        CredentialKind.ApiKey => "api_key",
        CredentialKind.Token => "token",
        _ => "none",
    };

    public static string Name(SubjectKind kind) => kind switch
    {
        SubjectKind.Anonymous => "anonymous",
        SubjectKind.System => "system",
        SubjectKind.Operator => "operator",
        _ => "user",
    };

    public static string Name(ProductEventOutcome outcome) => outcome switch
    {
        ProductEventOutcome.Refused => "refused",
        ProductEventOutcome.Failed => "failed",
        ProductEventOutcome.Cancelled => "cancelled",
        _ => "ok",
    };

    /// <summary>A refusal is the platform saying no; only a bug or an unavailable store failed, and a caller that stopped waiting cancelled.</summary>
    public static string Outcome(Error? error) => error switch
    {
        null => "ok",
        { Code: LeveeErrors.Cancelled } => "cancelled",
        { Kind: ErrorKind.Internal } or { Transient: true } => "failed",
        _ => "refused",
    };

    /// <summary>
    /// The operation's event name, or null when it's none: one that declares so, or an internal read that declares nothing,
    /// which the platform sends itself (a credential checked before there's a caller, a lookup on every request), no step of
    /// anyone's: on every request, it would drown what callers did. <c>[ProductEvent]</c> on it makes it one.
    /// </summary>
    public static string? EventOf(OperationDescriptor operation) => operation.Get<ProductEventAttribute>() switch
    {
        { Ignore: true } => null,
        { } declared => declared.Name ?? operation.Name,
        null when operation.Internal && operation.ReadOnly => null,
        _ => operation.Name,
    };

    /// <summary>
    /// The operation's own event as a tenant's webhooks are sent it, or null where its declaration means no tenant ever is: an
    /// internal or read-only one, or a write whose record is no one partition's whole scope (the platform's, no one's, a
    /// parent's level) or reaches every holder's rows. What the audit's writer publishes and what a subscription may name.
    /// </summary>
    public static string? PublishedOf(OperationDescriptor operation) =>
        operation.Internal || operation.ReadOnly || operation.Platform || operation.Unscoped || operation.Level != ScopeLevel.Partition
            || operation.Holders == Holders.Any
            ? null
            : EventOf(operation);

    /// <summary>A declared event's name: its attribute's, or its type's.</summary>
    public static string EventOf(Type declared) =>
        (declared.GetCustomAttributes(typeof(ProductEventAttribute), inherit: false).FirstOrDefault() as ProductEventAttribute)?.Name ?? declared.Name;

    /// <summary>
    /// Whether <paramref name="product"/> is <paramref name="type"/>'s: an operation's by its catalog name, a declared event's by
    /// its declared name, the one the catalog holds steady. A declared record's CLR name is free to move (a namespace, a type's
    /// own name), so it's never what an event is known by.
    /// </summary>
    public static bool Is(ProductEvent product, Type type) =>
        product.Kind == "custom" ? Declared(type) && product.Event == EventOf(type) : product.Declared is { } declared && declared == type;

    public static bool Declared(Type type) =>
        type.IsDefined(typeof(ProductEventAttribute), inherit: false) && !type.GetInterfaces().Any(i => i == typeof(IOperation));

    public static JsonElement? Json(string? json)
    {
        if (json is null)
        {
            return null;
        }
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>The release that writes events: the entry assembly's informational version, without its source hash.</summary>
    public static string? EntryVersion() =>
        (System.Reflection.Assembly.GetEntryAssembly()?.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), inherit: false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion.Split('+')[0];
}

/// <summary>A declared event a handler tracked: its type, its name and its members as the audit keeps them, redacted.</summary>
internal sealed record TrackedEvent(Type Type, string Name, string Properties);

/// <summary>
/// What's observed in the process and has no row to be read from (a refusal, a read, a stream, a request), handed to every
/// drain's own buffer: a slow or failing drain fills its own and drops from it, never another's. And to each tap a test
/// composed (Levee.Testing's capture), as Levee built it, whatever a drain's filter takes.
/// </summary>
internal sealed class ObservedEvents(IReadOnlyList<ObservedBuffer> drains, string? appVersion, IReadOnlyList<IObservedTap>? taps = null)
{
    public string? AppVersion { get; } = appVersion;

    public IReadOnlyList<ObservedBuffer> Drains { get; } = drains;

    public IReadOnlyList<IObservedTap> Taps { get; } = taps ?? [];

    public ObservedBuffer Of(string drain) => Drains.First(d => d.Drain == drain);

    /// <summary>Into each drain's buffer that takes it: one drain's filter failing drops it from that drain alone.</summary>
    public void Publish(ProductEvent observed)
    {
        foreach (var each in Drains)
        {
            each.Publish(observed);
        }
        foreach (var tap in Taps)
        {
            try
            {
                tap.Publish(observed);
            }
            catch (Exception)
            {
                // A test's tap failing loses the event for that tap alone, as a drain's filter failing does.
            }
        }
    }

    public static string NewId() => Guid.CreateVersion7().ToString();

    /// <summary>The app's, where a drain takes observed events or a test taps them; null where none does, so nothing is built for them.</summary>
    public static ObservedEvents? In(IServiceProvider services) =>
        services.GetService(typeof(ObservedEvents)) is ObservedEvents events && (events.Drains.Count > 0 || events.Taps.Count > 0) ? events : null;
}

/// <summary>Where a test sees each observed event as Levee built it (Levee.Testing's <c>AddLeveeObservedEvents</c>); never the app's.</summary>
internal interface IObservedTap
{
    /// <summary>Told on the call's own path: it never blocks or throws.</summary>
    void Publish(ProductEvent observed);
}

/// <summary>
/// One drain's observed events, bounded: when its drain can't keep up, what doesn't fit is dropped and counted, never waited
/// for, since a call never waits on analytics.
/// </summary>
internal sealed class ObservedBuffer
{
    private readonly Channel<ProductEvent> _channel;
    private long _dropped;

    private readonly Func<ProductEvent, bool>? _takes;

    /// <param name="drain">The drain's name.</param>
    /// <param name="capacity">How many wait before the newest are dropped.</param>
    /// <param name="takes">The drain's filter: what it doesn't take is never buffered for it, so it costs it nothing.</param>
    public ObservedBuffer(string drain, int capacity, Func<ProductEvent, bool>? takes = null)
    {
        Drain = drain;
        _takes = takes;
        _channel = Channel.CreateBounded<ProductEvent>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
        }, _ => Interlocked.Increment(ref _dropped));
    }

    public string Drain { get; }

    public ChannelReader<ProductEvent> Reader => _channel.Reader;

    public void Publish(ProductEvent observed)
    {
        bool taken;
        try
        {
            taken = _takes?.Invoke(observed) ?? true;
        }
        catch (Exception)
        {
            // The drain's own filter failing loses the event for that drain, counted as one it had no room for.
            Interlocked.Increment(ref _dropped);
            return;
        }
        if (taken && !_channel.Writer.TryWrite(observed))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    /// <summary>How many were dropped since this was last asked.</summary>
    public long TakeDropped() => Interlocked.Exchange(ref _dropped, 0);
}

/// <summary>
/// The reference drain: each batch a file of its own in <paramref name="directory"/>, named by its <see cref="EventBatch.Id"/>,
/// one event per line, its members snake_cased (<c>event_id</c>). A retried batch overwrites its file, whole, as an object
/// store's drain overwrites its object: for development and tests, or a shipper that collects the directory.
/// </summary>
public sealed class JsonLinesEventDrain(string directory) : IEventDrain
{
    /// <summary>How each line is written.</summary>
    internal static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The batch as its file holds it, UTF-8, so every drain of Levee's writes the same lines.</summary>
    internal static byte[] Lines(EventBatch batch)
    {
        using var lines = new MemoryStream();
        foreach (var each in batch.Events)
        {
            JsonSerializer.Serialize(lines, each, Options);
            lines.WriteByte((byte)'\n');
        }
        return lines.ToArray();
    }

    public async Task DeliverAsync(EventBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        Directory.CreateDirectory(directory);
        // Written aside and moved over: a reader never sees half a batch, and a retry replaces the whole of it.
        var path = Path.Combine(directory, batch.Id + ".jsonl");
        var writing = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(writing, Lines(batch), ct);
        File.Move(writing, path, overwrite: true);
    }
}

/// <summary>The product events an observed call makes, written from its <see cref="Observation"/> alone, as its span and metric are.</summary>
internal static class ObservedFacts
{
    public const string DroppedKind = "events.dropped";

    public const string ProviderKind = "provider.attempt";

    public const string UsageKind = "usage";

    public static IEnumerable<ProductEvent> Of(Observation observed, TimeSpan elapsed, string? appVersion)
    {
        // A recheck is the stream going on, not a call; a write that committed is read from its audit record, and one answered
        // from its idempotency key did nothing new.
        if (observed.Call == Call.Recheck || (observed.Call == Call.Send && !observed.Operation.ReadOnly && observed.Error is null))
        {
            yield break;
        }
        // An operation that's no event of its own (Ignore, an unmarked internal read) still sends what its handler tracked.
        var name = EventFacts.EventOf(observed.Operation);
        var call = Base(observed.Operation, name ?? observed.Operation.Name, observed.Principal, observed.Credential, observed.Scope, observed.Entry, observed.TraceId, appVersion) with
        {
            EventId = ObservedEvents.NewId(),
            Kind = observed.Call == Call.Open ? "subscription.open" : "operation",
            At = observed.At,
            Outcome = EventFacts.Outcome(observed.Error),
            ErrorKind = observed.Error is { } error ? OneKind.Name(error.Kind) : null,
            ErrorCode = observed.Error?.Code,
            Input = EventFacts.Json(observed.Input),
            Result = observed.Error is null ? EventFacts.Json(observed.Result) : null,
            DurationMs = elapsed.TotalMilliseconds,
            Http = observed.Http?.Answered(observed.Error),
            Ui = observed.Http?.Ui,
            Declared = observed.Operation.InputType,
        };
        if (name is not null)
        {
            yield return call;
        }
        if (observed.Error is null)
        {
            foreach (var tracked in observed.Tracked)
            {
                yield return call with
                {
                    EventId = ObservedEvents.NewId(),
                    Kind = "custom",
                    Event = tracked.Name,
                    Input = null,
                    Result = null,
                    Properties = EventFacts.Json(tracked.Properties),
                    Declared = tracked.Type,
                };
            }
        }
    }

    /// <summary>
    /// A vendor's send under <paramref name="caller"/>, null outside any handler: an attempt that failed unanswered
    /// (<paramref name="error"/>), one answered <paramref name="status"/>, or one saved (neither).
    /// </summary>
    public static ProductEvent Provider(ProviderCaller? caller, ProductEventProvider provider, DateTimeOffset at, int? status, Error? error, double? durationMs,
        string? traceId, string? appVersion) => new()
        {
            EventId = ObservedEvents.NewId(),
            Source = EventFacts.Observed,
            Kind = ProviderKind,
            Event = $"{provider.Name} {provider.Action}",
            At = at,
            Operation = caller?.Operation,
            Scope = caller?.Scope.Key,
            Holder = HolderOf(caller?.Scope),
            Subject = caller?.Principal.Subject,
            SubjectKind = caller is null ? null : EventFacts.Name(Dispatcher.KindOf(caller.Principal)),
            Credential = EventFacts.Name(caller?.Credential),
            Entry = EventFacts.Name(caller?.Entry ?? Entry.App),
            // What Levee answers itself (a rate limit, the vendor's own failure) failed; any other answer but a 2xx is the vendor refusing.
            Outcome = error is not null ? EventFacts.Outcome(error)
                : status switch { 429 or 408 or >= 500 => "failed", null or (>= 200 and < 300) => "ok", _ => "refused" },
            ErrorKind = error is null ? null : OneKind.Name(error.Kind),
            ErrorCode = error?.Code,
            DurationMs = durationMs,
            TraceId = traceId,
            AppVersion = appVersion,
            Provider = provider,
        };

    /// <summary>An adapter's report of <paramref name="usage"/>, under <paramref name="caller"/>, the call it was reported in.</summary>
    public static ProductEvent Usage(ProviderCaller caller, ProductEventUsage usage, DateTimeOffset at, string? traceId, string? appVersion) => new()
    {
        EventId = ObservedEvents.NewId(),
        Source = EventFacts.Observed,
        Kind = UsageKind,
        Event = usage.Meter,
        At = at,
        Operation = caller.Operation,
        Scope = caller.Scope.Key,
        Holder = HolderOf(caller.Scope),
        Subject = caller.Principal.Subject,
        SubjectKind = EventFacts.Name(Dispatcher.KindOf(caller.Principal)),
        Credential = EventFacts.Name(caller.Credential),
        Entry = EventFacts.Name(caller.Entry),
        TraceId = traceId,
        AppVersion = appVersion,
        Usage = usage,
    };

    /// <summary>A stream's end, however it ended: its reader done with it (<c>ok</c>), its handler failing mid-way, or cancelled.</summary>
    public static ProductEvent? Closed(SubscriptionContext context, StreamFacts facts, DateTimeOffset at, TimeSpan open, Error? error, string? appVersion) =>
        EventFacts.EventOf(context.Descriptor) is { } name
            ? Base(context.Descriptor, name, context.Principal, facts.Credential, context.Scope, facts.Entry, facts.TraceId, appVersion) with
            {
                EventId = ObservedEvents.NewId(),
                Kind = "subscription.close",
                At = at,
                Outcome = EventFacts.Outcome(error),
                ErrorKind = error is null ? null : OneKind.Name(error.Kind),
                ErrorCode = error?.Code,
                DurationMs = open.TotalMilliseconds,
                Declared = context.Descriptor.InputType,
            }
            : null;

    /// <summary>
    /// What its transaction held, as the audit keeps it of a write: the platform's own work for a holder holds its input's. A
    /// call refused before it had a scope held nothing, whatever its credentials give it: a holder names no one outside its scope.
    /// </summary>
    private static string? HolderOf(WorkScope? scope) => scope is { EveryHolder: false } held ? held.Holder : null;

    private static ProductEvent Base(OperationDescriptor operation, string name, Principal? principal, CredentialKind? credential, WorkScope? scope, Entry entry,
        string? traceId, string? appVersion) => new()
        {
            EventId = "",
            Source = EventFacts.Observed,
            Kind = "operation",
            Event = name,
            At = default,
            Operation = operation.Name,
            Scope = scope?.Key,
            Holder = HolderOf(scope),
            Subject = principal?.Subject,
            SubjectKind = principal is null ? null : EventFacts.Name(Dispatcher.KindOf(principal)),
            Credential = EventFacts.Name(credential),
            Entry = EventFacts.Name(entry),
            TraceId = traceId,
            AppVersion = appVersion,
        };
}

/// <summary>What the pipeline refuses of an event a handler tracks, with its fix.</summary>
internal static class EventChecks
{
    private const string Area = "Product events";

    public static readonly RunTimeCheck TrackedNoEvent = new(Area,
        "{0} tracked a {1}, which isn't a product event, so nothing names it or redacts it. Fix: declare it a [ProductEvent] record in Contracts, "
        + "its members in the contract language: [ProductEvent] public sealed record {1}(...).");
}
