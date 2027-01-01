using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee;

// The records a Host's dev sink sends and the launcher's collector keeps, compiled into both (Levee, Levee.Cli) from this
// one file, so neither side can drift from the other. Allowlisted: a member that isn't here never crosses.

/// <summary>The shapes' version, written as <c>v</c> on each record; the collector drops one it doesn't know.</summary>
internal static class DevShapes
{
    public const int Version = 1;

    /// <summary>
    /// Environment variables <c>dotnet levee dev</c> hands each Host it runs in Development: where its collector listens
    /// (loopback) and the Host's own credential. Not an MSBuild or SDK property name, since every variable a watch runs with
    /// is one.
    /// </summary>
    public const string CollectorVariable = "LEVEE_DEV_COLLECTOR";

    public const string TokenVariable = "LEVEE_DEV_TOKEN";

    /// <summary>
    /// The public https URL <c>dotnet levee dev --public-url</c> names for a Host (a tunnel's), handed with the collector: its
    /// issuer, and the one origin beside this machine's its dev provider answers at, by approval alone.
    /// </summary>
    public const string PublicUrlVariable = "LEVEE_DEV_PUBLIC_URL";

    public const string TracesIngest = "/ingest/traces";

    public const string SendsIngest = "/ingest/sends";

    public const string SignInArm = "/signin/arm";

    public const string SignInTake = "/signin/take";

    /// <summary>
    /// The stand-ins' state under dev, which every Host of the run reads and writes over its own credential: a provider's
    /// scenario and generation, a person's state, a control's choice and reset. What's under it is the collector's alone.
    /// </summary>
    public const string StandIns = "/standins";

    public static string StandIn(string provider) => $"{StandIns}/{Uri.EscapeDataString(provider)}";

    public static string StandInScenario(string provider) => $"{StandIn(provider)}/scenario";

    public static string StandInPerson(string provider, string person) => $"{StandIn(provider)}/people/{Uri.EscapeDataString(person)}";

    public static string StandInReset(string provider) => $"{StandIn(provider)}/reset";

    /// <summary>A stand-in's state for one person, serialized, at most; a provider's name, a person's and a scenario's, in characters.</summary>
    public const int StandInBytes = 64 * 1024;

    public const int StandInName = 200;

    /// <summary>A record bigger than this, serialized, is dropped: one call's capture can't crowd the others out of the ring.</summary>
    public const int TraceBytes = 64 * 1024;

    public const int SendBytes = 256 * 1024;

    // What a record holds at most; a capture keeps the first of each and the collector drops a record past any of them.
    public const int Steps = 64;

    public const int Statements = 100;

    public const int Enqueues = 32;

    public const int Recipients = 16;

    /// <summary>The longest thrown type's name a record carries: a generic's full name can run past any sense.</summary>
    public const int TypeName = 512;

    /// <summary>
    /// A collector URL as dev hands it, checked before anything carries the token to it: http, a loopback address's literal,
    /// nothing past its origin.
    /// </summary>
    public static bool Loopback(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp && uri.AbsolutePath == "/" && uri.Query.Length == 0
        && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0 && uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
        && System.Net.IPAddress.TryParse(uri.Host, out var address) && System.Net.IPAddress.IsLoopback(address);

    /// <summary>A call's or a send's id, and so a job's link to the call that enqueued it: 32 lowercase hex digits, time-ordered.</summary>
    public static string NewId() => Guid.CreateVersion7().ToString("N");
}

/// <summary>camelCase, enums as camelCase strings.</summary>
internal static class DevJson
{
    /// <summary>
    /// What a Host or the CLI sends and the collector takes: every member written, a null one as null, and each the
    /// record's constructor names required, non-null where it's declared so. A record missing one (a send's
    /// <c>codeBearing</c>, which decides what the inbox shows) is refused, never filled in with a default.
    /// </summary>
    public static JsonSerializerOptions Wire { get; } = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    /// <summary>What the collector serves (the CLI, the UI): a member that's null left out.</summary>
    public static JsonSerializerOptions Served { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };
}

/// <summary>
/// What a call is. An event a drain delivers is no call of its own: it's delivered to the app's sink, not dispatched, and
/// what it leads to (a job, an operation) is traced as that call.
/// </summary>
internal enum DevCallKind
{
    Operation,
    Query,
    Job,
    Inbound,
}

internal enum DevPrincipalKind
{
    Member,
    Guest,
    Staff,
    Platform,
    Anonymous,

    /// <summary>A server's client or a key bound to a scope (<c>Caller.Client</c>, <c>Caller.ParentClient</c>): no person.</summary>
    Client,

    /// <summary>A third-party client acting for the member who consented to it.</summary>
    Delegate,
}

internal enum DevStepName
{
    Authorize,
    Scope,
    Admission,
    Handler,
    Sql,
    Audit,
    Enqueue,
    Commit,
    Rollback,
    Provider,
}

internal enum DevDisposition
{
    Captured,
    PassedThrough,
    Refused,
}

internal enum DevStatus
{
    Ok,
    Refused,
    Failed,
}

internal enum DevChannel
{
    Email,
    Sms,
    Push,
    Webhook,
    Other,
}

/// <summary>
/// One dispatched call, by an id of its own (a job's retry is a new call). Its W3C trace and span are for correlation only:
/// absent, or shared between calls. A job attempt's <c>LinkedCallId</c> is the call that enqueued it: linked to, never a
/// child of. <c>Entry</c> is where it came in: <c>http</c>, <c>mcp</c>, <c>job</c>, <c>event</c>, <c>inbound</c>.
/// </summary>
internal sealed record DevTrace(
    string CallId,
    string? TraceId,
    string? SpanId,
    string? LinkedCallId,
    string Operation,
    DevCallKind Kind,
    string Entry,
    DevPrincipal Principal,
    DateTimeOffset StartedAt,
    double DurationMs,
    IReadOnlyList<DevStep> Steps,
    IReadOnlyList<DevSql> Sql,
    IReadOnlyList<DevEnqueued> Enqueued,
    DevOutcome Outcome)
{
    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;

    /// <summary>The call this one was dispatched from (a handler's or a process step's send): its caller, unlike <c>LinkedCallId</c>'s enqueuer.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ParentCallId { get; init; }

    /// <summary>The job and the attempt of it this call is, for a job's attempt (or a process's): what its row's errors name it by.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DevJobRun? Job { get; init; }
}

/// <param name="Queue">The queue it's in, as <c>JobQueue.Of</c> names it: a job's id is one queue's, and a checkout's runs can each have their own.</param>
/// <param name="Id">The job's id in that queue.</param>
/// <param name="Attempt">Which attempt of it, as Oxbow numbers them (from 1) and its row's errors record them.</param>
internal sealed record DevJobRun(string Queue, long Id, int Attempt);

internal sealed record DevPrincipal(string? Subject, DevPrincipalKind Kind, string? Scope)
{
    /// <summary>
    /// The holder inside <c>Scope</c> the call was held to (an agent, a source), as the app's opaque key names it, else the one
    /// its caller holds; absent for a call of the whole scope. Not a constructor member, so a record from a Host without it reads.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Holder { get; init; }
}

/// <summary>A step of a call; a <see cref="DevStepName.Provider"/> step carries the provider call it made, every other none.</summary>
internal sealed record DevStep(DevStepName Name, DateTimeOffset At, double DurationMs, string? Detail, DevProviderCall? Call);

/// <summary>
/// A call to a vendor's API under dev: captured (answered without the network: a declared delivery, its
/// <see cref="DevSend"/> beside it, a stand-in's answer, a drop, or a recording's, <c>Replayed</c>), passed through to the
/// real vendor (its provider let through), or refused before the network. <c>Status</c> is the vendor's HTTP status, when
/// it was reached.
/// </summary>
internal sealed record DevProviderCall(string Provider, string Action, DevDisposition Disposition, int? Status)
{
    /// <summary>
    /// Answered from what a recorded provider kept (<c>--record</c>, a stand-in's <c>Vendor.Recorded()</c>), never the vendor
    /// nor a delivery's capture: its disposition stays <see cref="DevDisposition.Captured"/>, which a collector of an earlier
    /// version reads. Absent otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Replayed { get; init; }
}

/// <summary>A statement's text with every literal a placeholder, never a parameter's value; absent when it couldn't be stripped safely.</summary>
internal sealed record DevSql(string? Text, double DurationMs, int? Rows)
{
    /// <summary>
    /// The login it ran as: the one its data source signs in as, where Levee built a data source of that name; absent
    /// otherwise. Not a constructor member, so a record from a Host without it reads.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Role { get; init; }
}

internal sealed record DevEnqueued(string Kind, string Name);

/// <summary>
/// How a call ended; its message Levee's own, never an exception's text. <c>Thrown</c> is the type of what a call that
/// failed as a bug threw, by its full name alone, as the process that caught it read it.
/// </summary>
internal sealed record DevOutcome(DevStatus Status, string? ErrorCode, string? Rule, string? Fix, string? Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Thrown = null);

/// <summary>
/// A delivery the app declared, captured instead of sent; a call to a provider that isn't one is never a send. One
/// <c>CodeBearing</c> (a sign-in code, magic link, invitation) has its subject and bodies served only through the
/// collector's <c>/codes</c> lookup.
/// </summary>
internal sealed record DevSend(
    string Id,
    string CallId,
    DevChannel Channel,
    string Provider,
    string Action,
    IReadOnlyList<string> To,
    string? Subject,
    string? Text,
    string? Html,
    DateTimeOffset At,
    bool CodeBearing)
{
    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;

    /// <summary>As every route but <c>/codes</c> serves it.</summary>
    public DevSend Listed() => CodeBearing ? this with { Subject = null, Text = null, Html = null } : this;
}

/// <summary>
/// Who the next sign-in through a stood-in scheme is, without the dev provider's page: an email (its subject the email,
/// lower-cased) or, without an <c>@</c>, a subject alone. Taken once, by the first sign-in that fits it: <c>Scheme</c>'s,
/// any scheme of <c>Tenant</c>'s partition, a web whose client is <c>Client</c>; each null for any.
/// </summary>
internal sealed record DevSignInArm(string As, string? Scheme, string? Tenant, string? Client)
{
    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;

    /// <summary>The most an identity or a name in an arm may be: what a person types, never a document.</summary>
    public const int Longest = 256;

    /// <summary>
    /// The one sign-in it approves, by the code the dev provider's page shows (<see cref="Code"/>), where it's held to one: never
    /// taken by any other, and the only kind taken while a public URL is served.
    /// </summary>
    public string? Challenge { get; init; }

    /// <summary>A code's letters: eight of base32's, read aloud and typed without confusion.</summary>
    public const int CodeLength = 8;

    /// <summary>A code as typed, as it's compared: its letters upper-cased, its dashes and spaces dropped.</summary>
    public static string Code(string typed) => string.Concat(typed.Where(c => c is not ('-' or ' '))).ToUpperInvariant();

    /// <summary>Whether <paramref name="code"/>, as <see cref="Code"/> leaves it, is one a page shows: eight of base32's letters.</summary>
    public static bool IsCode(string code) => code.Length == CodeLength && code.All(c => c is >= 'A' and <= 'Z' or >= '2' and <= '7');

    public bool Fits(DevSignInTake take) =>
        string.Equals(Challenge, take.Challenge, StringComparison.Ordinal)
        && (Scheme is null || string.Equals(Scheme, take.Scheme, StringComparison.Ordinal))
        && (Tenant is null || string.Equals(Tenant, take.Partition, StringComparison.Ordinal))
        && (Client is null || string.Equals(Client, take.Client, StringComparison.Ordinal));
}

/// <summary>A Host's ask, as its dev provider is about to show its page: the scheme, its tenant's partition and the web's client, where known.</summary>
internal sealed record DevSignInTake(string Scheme, string? Partition, string? Client)
{
    /// <summary>The code of the sign-in the page shows, where it answers only by approval.</summary>
    public string? Challenge { get; init; }

    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;
}

/// <summary>An arm as the collector holds it: until when.</summary>
internal sealed record DevSignInArmed(DevSignInArm Arm, DateTimeOffset Expires)
{
    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;
}

/// <summary>A provider's stand-in as the collector holds it: its scenario (null, its default) and its generation.</summary>
internal sealed record DevStandIn(string? Scenario, string Generation)
{
    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;
}

/// <summary>A control's choice of a provider's scenario, null for its default stand-in.</summary>
internal sealed record DevStandInChoice(string? Scenario)
{
    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;
}

/// <summary>A person's stand-in state (null, none kept) and the provider's generation it was read under.</summary>
internal sealed record DevStandInPerson(string? State, string Generation)
{
    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;
}

/// <summary>What a stand-in keeps of a person, only while the provider's generation is still <c>Generation</c>.</summary>
internal sealed record DevStandInKeep(string State, string Generation)
{
    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;
}

/// <summary>Whether a keep was kept, and the provider's generation as it is now.</summary>
internal sealed record DevStandInKept(bool Kept, string Generation)
{
    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;
}

/// <summary>A control's reset of one person's stand-in state, or every person's where null: the provider's generation moves.</summary>
internal sealed record DevStandInReset(string? Person)
{
    [JsonRequired]
    [JsonPropertyOrder(-1)]
    public int V { get; init; } = DevShapes.Version;
}
