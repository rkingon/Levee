using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Levee.Http;

/// <summary>A typed client as registered: its provider's name, the named HttpClient it sends through, its options and its wire.</summary>
internal sealed record ProviderRegistration(Type Client, string Name, string ClientName, ProviderOptions Options, JsonSerializerOptions Wire)
{
    /// <summary>
    /// The base address as its registration makes it, apart from any configuration of the named client after: what a client
    /// that carries Levee's own credential (a client-credentials token) is held to.
    /// </summary>
    public Func<IServiceProvider, Uri?>? Address { get; set; }

    /// <summary>Sends to tenants' endpoints (<c>AddLeveeEndpointProvider</c>), each send's own, rather than one vendor's address.</summary>
    public bool Endpoint { get; init; }

    /// <summary>Its actions that keep their answers (<see cref="ProviderActionAttribute.Keeps"/>): with any, no handler of the app's may stand between it and the wire.</summary>
    public IReadOnlyList<string> Kept { get; set; } = [];

    /// <summary>A tenant's endpoint may resolve to loopback: Development's alone.</summary>
    public bool Localhost { get; init; }

    /// <summary>
    /// A token endpoint Levee exchanges a user's consent at (<c>AddLeveeAuthorizationCode</c>): its pipeline Levee's own, built
    /// apart from the factory, so its answer is the wire's and a connection never made is known as one.
    /// </summary>
    public bool Grant { get; init; }

    /// <summary>What its typed client declares it uses in Development (<see cref="ProviderAttribute.Dev"/>); 0 where it declares nothing.</summary>
    public DevUses Dev { get; init; }

    /// <summary>Declared in a project that ships: its assembly's role, as generated, isn't a test's (a test's providers are its own fakes').</summary>
    public bool Ships { get; init; }

    /// <summary>Whether every action is a declared delivery (dev-inbox's <c>[Delivers]</c>), which its capture answers in Development.</summary>
    public bool AllDelivered { get; init; }

    /// <summary>Whether it must have the stand-in its project declares, as the build holds it (LEVEE205).</summary>
    public bool NeedsStandIn => StandInRule.NeedsStandIn(Ships, (int)Dev, AllDelivered);

    /// <summary>Another Levee platform (<see cref="ProviderAttribute.Platform"/>): its wire is the contract's, and its address its operations'.</summary>
    public bool Platform { get; init; }

    /// <summary>The provider a token endpoint's registration is had for: its token is answered in Development as that provider is.</summary>
    public string? Owner { get; init; }

    public static ProviderRegistration Of<TClient>(ProviderOptions options)
        where TClient : class
    {
        var declared = typeof(TClient).GetCustomAttribute<ProviderAttribute>()
            ?? throw new InvalidOperationException(
                $"{typeof(TClient).Name} is registered as a typed provider client, but doesn't name its provider: mark it [Provider(\"name\")], the name its calls are logged and traced under.");
        if (string.IsNullOrWhiteSpace(declared.Name))
        {
            throw new InvalidOperationException($"{typeof(TClient).Name}'s [Provider] names no provider.");
        }
        // Held as the build holds it (LEVEE205): a value none of the six names would otherwise reach the vendor in Development.
        if (!StandInRule.Declarable((int)declared.Dev))
        {
            throw new InvalidOperationException(
                $"{typeof(TClient).Name}'s [Provider(\"{declared.Name}\")] declares (DevUses){(int)declared.Dev}, which isn't one of the six ways. "
                + $"Fix: [Provider(\"{declared.Name}\", Dev = DevUses.Sandbox)] (StandIn, Local, Off, Drop, or Real with Because = \"<why>\"), or leave Dev unset for the stand-in beside it.");
        }
        if (declared.Platform && declared.Naming != JsonKnownNamingPolicy.Unspecified)
        {
            throw new InvalidOperationException(ProviderChecks.PlatformNamed.Format(typeof(TClient).Name, declared.Name, declared.Naming));
        }
        ProviderActions<TClient>.Check();
        return new(typeof(TClient), declared.Name, $"Levee.Http:{typeof(TClient).FullName}", options.Checked(declared.Name),
            declared.Platform ? LeveeJson.Answers : WireOf(declared.Naming))
        {
            Platform = declared.Platform,
            Dev = declared.Dev,
            Ships = typeof(TClient).Assembly.GetCustomAttribute<LeveeRoleAttribute>() is { Role: var role } && !TestRoles.Includes(role),
            AllDelivered = ProviderActionSet.AllDelivered(typeof(TClient)),
        };
    }

    /// <summary>
    /// The vendor's wire, as strict as the contract's (<see cref="LeveeJson.Options"/>) where strictness is what makes the record
    /// its schema: a required member missing, a null where the record says there's none, a member sent twice, a number as a
    /// string, an enum by number, each refused. A member the record doesn't name is skipped: a vendor adds fields without
    /// notice, and what the action needs is still held to the record, so a field renamed is a required one missing.
    /// </summary>
    internal static JsonSerializerOptions WireOf(JsonKnownNamingPolicy naming)
    {
        var policy = naming switch
        {
            JsonKnownNamingPolicy.SnakeCaseLower => JsonNamingPolicy.SnakeCaseLower,
            JsonKnownNamingPolicy.SnakeCaseUpper => JsonNamingPolicy.SnakeCaseUpper,
            JsonKnownNamingPolicy.KebabCaseLower => JsonNamingPolicy.KebabCaseLower,
            JsonKnownNamingPolicy.KebabCaseUpper => JsonNamingPolicy.KebabCaseUpper,
            _ => JsonNamingPolicy.CamelCase,
        };
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = policy,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            AllowDuplicateProperties = false,
            NumberHandling = JsonNumberHandling.Strict,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        wire.Converters.Add(new JsonStringEnumConverter(policy, allowIntegerValues: false));
        wire.MakeReadOnly();
        return wire;
    }
}

/// <summary>
/// What a call is at the vendor: one of a typed client's actions, as its method declares it (<paramref name="Key"/> is where a
/// keyed one sends its key). The send path reads a call's contract here alone.
/// </summary>
internal sealed record ProviderAction(string Name, Acts Acts, ActionKey? Key, bool Billed, string? SendIdHeader = null)
{
    /// <summary>The IETF's header for a request's idempotency key (draft-ietf-httpapi-idempotency-key-header), which most vendors take.</summary>
    public const string StandardKeyHeader = "Idempotency-Key";

    /// <summary>An exchange that may never be sent twice (a refresh token or an authorization code, spent as it's sent): <see cref="UnrepeatableActionAttribute"/>.</summary>
    public bool Unrepeatable { get; init; }

    /// <summary>A read of who consented, which a pending consent's token is sent with once: <see cref="ProviderActionAttribute.ReadsWhoConsented"/>.</summary>
    public bool ReadsWhoConsented { get; init; }

    /// <summary>How its answers are kept (<see cref="ProviderActionAttribute.Keeps"/>), or null where they aren't.</summary>
    public KeptAction? Kept { get; init; }

    /// <summary>
    /// Whether an attempt that may have reached the vendor may be sent again: a billed one may have been charged, one done
    /// once may have acted, and an unrepeatable one spent what it sent.
    /// </summary>
    public Resend Resend => Billed || Acts == Acts.Once || Unrepeatable ? Resend.BeforeTheWire : Resend.Freely;
}

/// <summary>Whether a call's attempt is sent again (<see cref="ProviderAction.Resend"/>).</summary>
internal enum Resend
{
    /// <summary>After any transient failure: sent again, it does nothing twice (by what it does, or by its key).</summary>
    Freely,

    /// <summary>Only after one that failed before it was handed to the transport: once it may have reached the vendor, never.</summary>
    BeforeTheWire,
}

/// <summary>
/// On an action of one of Levee's own typed clients: an exchange that may never be sent twice, since sending it spends what it
/// carries (a refresh token rotated, an authorization code consumed). Its attempt is retried only before the wire, and the
/// edge refuses a second hand-off of one. Levee's alone: an app's action that acts once is <see cref="Acts.Once"/>, under a marker.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
internal sealed class UnrepeatableActionAttribute : Attribute;

/// <summary>Where a keyed action's key goes: a header's name, a query parameter's, or a top-level member of its body, as the wire names it.</summary>
internal readonly record struct ActionKey(KeyPlace Place, string Name)
{
    /// <summary>Where it is, to name in a refusal: never the key.</summary>
    public string Where => Place switch
    {
        KeyPlace.Query => $"the query's {Name}",
        KeyPlace.Member => $"the body's {Name}",
        _ => Name,
    };
}

internal enum KeyPlace
{
    Header,
    Query,
    Member,
}

/// <summary>What a typed client refuses: as it's registered (a <see cref="StartupCheck"/>), and as an action is sent, before anything leaves.</summary>
internal static class ProviderChecks
{
    public static readonly StartupCheck PlatformNamed = new("Vendor calls",
        "{0}'s [Provider(\"{1}\")] is another Levee platform (Platform = true) and names its members {2}: a platform's wire is the contract's, which names them itself. "
        + "Fix: [Provider(\"{1}\", Platform = true)], with no Naming.");

    public static readonly RunTimeCheck PlatformRead = new("Vendor calls",
        "{0} {1} reads or asks for its answer as a Levee operation's ({2}), and {0} isn't declared another Levee platform, so nothing says its wire is the contract's. "
        + "Fix: where it is one, [Provider(\"{0}\", Platform = true)], its client written by dotnet levee connect <YourPlatform>; "
        + "a vendor's answer is one of its records, reply.Read<YourRecord>().");

    public static readonly RunTimeCheck PlatformUnheld = new("Vendor calls",
        "{0} {1} reads its answer with {2}, which holds the platform to nothing of its own: {3} "
        + "Fix: read it as the operation's contract has it (a positional record, a list or a scalar), as dotnet levee connect <YourPlatform> writes it.");

    public static readonly StartupCheck KeyHeaderUnkeyed = new("Vendor calls",
        "{0}.{1} acts {2} and names where a key goes, {3}: a key is what an Acts.ByKey action is held by. "
        + "Fix: declare it Acts.ByKey and send its key, or take {4} off.");

    public static readonly StartupCheck OnceKeyPlaced = new("Vendor calls",
        "{0}.{1} acts Once and names where a key goes, {2}: an Acts.Once action's key is held by Levee's marker, and the vendor reads none. "
        + "Fix: take {3} off; if the vendor reads a key there, declare it [ProviderAction(\"<your-action>\", Acts.ByKey)] instead.");

    public static readonly RunTimeCheck OnceUnprobed = new("Vendor calls",
        "{0} {1} acts once (Acts.Once), and was sent without the read that says whether an earlier send of its key landed: a run after a lost answer would send it again blind. "
        + "Fix: send it with its read, SendAsync(ProviderRequest.Post(\"<your-path>\", <yourBody>).WithIdempotencyKey(<yourSendId>), ct => <yourLandedRead>(<yourSendId>, ct), ct).");

    public static readonly RunTimeCheck ProbedNotOnce = new("Vendor calls",
        "{0} {1} acts {2}, and was sent with a read of whether it landed, which only an Acts.Once action is sent with. "
        + "Fix: send it SendAsync(<yourRequest>, ct); if the vendor holds it to no key, declare it [ProviderAction(\"{1}\", Acts.Once)].");

    public static readonly RunTimeCheck OnceHandedTwice = new("Vendor calls",
        "{0} {1} acts once, and a handler of the provider's sent one attempt of it to the vendor twice: the vendor acts on each, and the marker holds one. "
        + "Fix: send each attempt once from the provider's handlers (base.SendAsync once).");

    public static readonly RunTimeCheck OnceUnrecordable = new("Vendor calls",
        "{0} {1} acts once, and was sent from {2}'s handler where nothing keeps its marker: Levee.EntityFrameworkCore isn't composed. "
        + "Fix: compose the app's database with AddLeveePostgres<TContext>(); a test of the adapter alone registers services.AddLeveeOnceRecorder() (Levee.Testing).");

    public static readonly RunTimeCheck BytesOfAChange = new("Vendor calls",
        "{0} {1} acts {2}, and its read took the answer as bytes: what an action that changes the vendor answers is what it did, which the app is held to as one of the vendor's records. "
        + "Fix: read it as one, reply.Read<YourVendorRecord>(); a document the vendor keeps is fetched by an action of its own, [ProviderAction(\"<your-action>\", Acts.Reads)].");

    public static readonly RunTimeCheck BytesOfAStream = new("Vendor calls",
        "{0} {1} is streamed, and its read took the answer as bytes, which are read whole within the provider's cap. "
        + "Fix: send it whole, SendAsync(<yourRequest>, reply => reply.Bytes(\"<your/media-type>\"), ct).");

    public static readonly StartupCheck KeyPlacedTwice = new("Vendor calls",
        "{0}.{1} names its key in more than one place, {2}: a key goes where the vendor reads it, once. "
        + "Fix: keep the one the vendor's reference documents for this endpoint, [ProviderAction(..., Acts.ByKey, KeyHeader = \"<Your-Key-Header>\")], "
        + "KeyQuery = \"<your_key_parameter>\" or KeyMember = \"<your_key_member>\"; with none, the key goes in Idempotency-Key.");

    public static readonly StartupCheck KeyHeaderPropagated = new("Vendor calls",
        "{0}.{1} sends its key in {2}, a header .NET writes the current trace into, which Levee takes off every request before it leaves: the vendor would never read the key. "
        + "Fix: name the header the vendor reads its idempotency key from, KeyHeader = \"<Your-Key-Header>\".");

    public static readonly StartupCheck NamedTwice = new("Vendor calls",
        "{0} is registered as provider {1}, and {2} is provider {1} already: a provider's name is what its calls are logged, traced, recorded and authenticated by, so it's one registration's. "
        + "Fix: give each its own name, [Provider(\"<your_provider>\")], as the vendor's API it speaks for.");

    public static readonly StartupCheck SendIdHeaderUnbilled = new("Vendor calls",
        "{0}.{1} names a send id header, {2}, and isn't billed: a send id is what a billed send is recorded under. "
        + "Fix: declare it [ProviderAction(..., Billed = true, SendIdHeader = \"{2}\")] if the vendor bills each send, or take SendIdHeader off.");

    public static readonly StartupCheck SendIdHeaderIsTheKeys = new("Vendor calls",
        "{0}.{1} sends its key and its send id in one header, {2}: a key is the same on every send of one act, and a send id is each send's own. "
        + "Fix: name the header the vendor reads a request's id from, apart from its key's.");

    public static readonly StartupCheck EndpointTokened = new("Vendor calls",
        "{0} sends to tenants' endpoints, and is registered with client credentials, a token Levee would have from a vendor's token endpoint and "
        + "hand a host the tenant chose. Fix: take AddLeveeClientCredentials or AddLeveeConnectionClientCredentials off {0}; a send to a tenant's "
        + "endpoint is authenticated by a credential on its own row, ProviderCredential.Signed([<yourConnection>.<YourSecret>], s => s.<YourSecretMember>).");

    public static readonly RunTimeCheck ReservedForSigning = new("Vendor calls",
        "{0} {1} is signed, and sends its {2} in {3}, a header its signature takes. Fix: name another header the vendor reads it from, "
        + "or, for a signed action's idempotency key, KeyHeader = \"webhook-id\", which carries both.");

    public static readonly RunTimeCheck SignedIdChanged = new("Vendor calls",
        "{0} {1}'s webhook-id was changed by a handler of the provider's before it was sent: the tenant deduplicates on it, so each attempt would "
        + "be another delivery. Fix: leave webhook-id as Levee sets it; a handler of the provider's never touches a signed send's headers.");

    public static readonly RunTimeCheck SendIdHeaderSetByHand = new("Vendor calls",
        "{0} {1} sends its send id in {2}, and was sent with that header set by WithHeader: the id is the one its record is kept under. "
        + "Fix: take the WithHeader off; Levee sends the id.");

    public static readonly RunTimeCheck BilledAtParentLevel = new("Vendor calls",
        "{0} {1} is billed, and was sent from {2}, which runs at its caller's parent's level: a send is recorded under a partition's scope, and this has none, so it's refused before anything is sent. "
        + "Fix: send it from the partition's write the route hands the work to, which records it under that partition.");

    public static readonly RunTimeCheck TenantsSentAcrossScopes = new("Vendor calls",
        "{0} {1} carries {2} and was sent under {3}, a read kept AcrossScopes: its answer would be kept for every tenant, and a tenant's credential "
        + "answers for that tenant alone, so it's refused before anything is sent. Fix: send it with the provider's own credential, as its registration "
        + "authenticates it, or with one sealed on a connection the platform holds, its table migrationBuilder.ShareAcrossScopes(\"<your_table>\"); "
        + "or take AcrossScopes off {3}, so each scope's caller is answered its own.");

    public static readonly RunTimeCheck PlatformsUnheldAcrossScopes = new("Vendor calls",
        "{0} {1} carries {2}'s credential, from a table whose policy {3}'s snapshot showed only the platform writes, but {3} read it held to a "
        + "member or a parent, in a snapshot taken before its own lock on that table, and no read it was sent under held the table there since "
        + "before then: {4}, the read kept AcrossScopes it's sent under, holds it only through its own connection settings and database, and {3} "
        + "read elsewhere, so the policy may have changed in between, and it's refused before anything is sent. Fix: read the credential through "
        + "the same connection settings as {4}, or in {4} itself or a Platform = true read it sends, which hold the table as they prove it.");

    public static readonly RunTimeCheck SentFromFilter = new("Vendor calls",
        "{0} {1} was sent from {2}'s filter: a filter decides before its delivery is kept, so it reaches no vendor, a lookup or a billed read included, and the delivery is kept. "
        + "Fix: decide from the record or a read of the app's own data, await arrival.ReadAsync(new <YourLookup>(<YourArguments>), ct); ask the vendor from an operation the source's DeliverAsync sends once it's kept.");

    public static readonly RunTimeCheck SentFromDiscard = new("Vendor calls",
        "{0} {1} {2}, and is sent from a job's discard ({3}): a discard records what became of its job, and what it does is its own unit's, "
        + "so its record covers all of it. Fix: send nothing to a vendor from a discard; what the vendor must be told is a job of its own the "
        + "discard's handler enqueues.");

    public static readonly RunTimeCheck BilledOutsideOperation = new("Vendor calls",
        "{0} {1} is billed, and is sent outside any operation's handler or long step (an access policy, an admission, a hosted loop, a Tool's own work, "
        + "work a step left running or that ended with it): there's no operation or process for its record to be held to, so it's refused before anything is sent. "
        + "Fix: send it from the handler of the operation that needs it, through its port, or from a process's long step's adapter "
        + "(context.LongStepAsync) where the call runs for minutes; scheduled work is an operation a periodic job sends. "
        + "A test of the adapter alone registers Levee.Testing's recorder, services.AddLeveeBilledSendRecorder(), and asserts what it recorded.");

    public static readonly RunTimeCheck BilledHandedTwice = new("Vendor calls",
        "{0} {1} is billed, and a handler of the provider's sent one attempt of it to the vendor twice: each is a charge, and one send is recorded. "
        + "Fix: send each attempt once from the provider's handlers (base.SendAsync once); Levee's retries are the ones that send again, and a billed send only after an attempt that failed before the wire.");

    public static readonly RunTimeCheck StreamDropped = new("Vendor calls",
        "{0} {1}'s read opened its answer's events and answered something else: nothing reads them, and the call can't end as they do. "
        + "Fix: answer what reply.Events(...) answers, and map its events in the adapter, outside the read: (await <yourApi>.<YourAction>(<yourArguments>, ct)).Map(stream => stream.Select(<yourMapping>)).");

    public static readonly RunTimeCheck StreamSentAgain = new("Vendor calls",
        "{0} {1}'s answer is streamed, and was sent to the vendor again after its first bytes arrived: the vendor has begun answering it, and would take the second as a request of its own. "
        + "Fix: send each attempt once from the provider's handlers (base.SendAsync once); a streamed answer that opened is never sent again, by Levee's retries or after its credential is refused.");

    public static readonly RunTimeCheck SentOutsideItsAttempt = new("Vendor calls",
        "{0} {1} was handed to the wire by a handler of the provider's after its attempt ended (a send it started and didn't await, or one it kept and sent later): "
        + "the call's answer, record and retries are its attempts', and one sent past them reaches the vendor unrecorded and untimed. "
        + "Fix: await base.SendAsync(request, cancellationToken) within the handler's SendAsync, and send nothing of the request after it returns.");

    public static readonly RunTimeCheck CallEnteredTwice = new("Vendor calls",
        "{0} {1} was handed to Levee's retries twice, by a handler put before them: each is a run of attempts of its own, of one send under one record. "
        + "Fix: send each request once from the handler (base.SendAsync once); Levee's retries are the ones that send again.");

    public static readonly RunTimeCheck SentSynchronously = new("Vendor calls",
        "{0} {1} was sent synchronously through the provider's handlers (base.Send, or HttpClient.Send): a provider's sends are asynchronous, held at the wire as each attempt leaves. "
        + "Fix: send it with await base.SendAsync(request, cancellationToken) from the handler, or the action's SendAsync.");

    public static readonly RunTimeCheck HandedTwice = new("Vendor calls",
        "{0} {1} is never sent again once it may have reached the vendor, and a handler of the provider's sent one attempt of it to the vendor twice: nothing holds the vendor to acting on it once (no key, or what it carries spent by the first). "
        + "Fix: send each attempt once from the provider's handlers (base.SendAsync once); Levee's retries send it again only after an attempt that failed before the wire.");

    public static readonly RunTimeCheck BilledUnrecordable = new("Vendor calls",
        "{0} {1} is billed, and was sent from {2} where nothing records it: Levee.EntityFrameworkCore isn't composed. "
        + "Fix: compose the app's database with AddLeveePostgres<TContext>(), which records each billed send.");

    public static readonly RunTimeCheck CredentialTwice = new("Vendor calls",
        "A request was given {0}'s credential after {1}'s: a request is authenticated by one connection, the one its billed send's record names. "
        + "Fix: send it WithCredential(<yourCredential>) once, the connection chosen for this call.");

    public static readonly RunTimeCheck CredentialSetByHand = new("Vendor calls",
        "{0} {1} sets {2} by hand and sends its per-call credential there too: the vendor would read one, and the record name the other's connection. "
        + "Fix: take the {2} set by hand off; WithCredential(<yourCredential>) sends it.");

    public static readonly StartupCheck ClientsOfBothKinds = new("Vendor calls",
        "{0} is registered with both one client of its own (AddLeveeClientCredentials) and a client per connection "
        + "(AddLeveeConnectionClientCredentials), so a send couldn't be told which. Fix: one of them: the provider's own client where the platform "
        + "calls as itself, or a client per connection where each tenant brings its own.");

    public static readonly RunTimeCheck ConnectionClientUnregistered = new("Vendor calls",
        "{0} {1} was sent with a connection's own client (ProviderCredential.ClientCredentials), but {0} has no token endpoint for one. "
        + "Fix: register it where the provider is, .AddLeveeConnectionClientCredentials<YourSettings, YourClient>(s => s.TokenUrl, c => c.ClientId, c => c.Secret).");

    public static readonly RunTimeCheck ConnectionClientOfAnotherKind = new("Vendor calls",
        "{0} {1} was sent with a connection's client sealed as a {2}, but {0}'s registration reads its id and secret from a {3}. "
        + "Fix: keep the connection's client as the {3} its registration names.");

    public static readonly RunTimeCheck ConnectionClientFromAnExchange = new("Vendor calls",
        "{0} {1}'s exchange answered a connection's own client (ProviderCredential.ClientCredentials), which an exchange can't have a token "
        + "for. Fix: send it WithCredential(ProviderCredential.ClientCredentials(<yourConnection>.<YourClient>)) itself, its provider registered "
        + "with AddLeveeConnectionClientCredentials.");

    public static readonly RunTimeCheck ConnectionClientMissing = new("Vendor calls",
        "{0} {1} was sent with no connection, but {0}'s calls are each authenticated by a connection's own client. "
        + "Fix: send it WithCredential(ProviderCredential.ClientCredentials(<yourConnection>.<YourClient>)), the connection the call is for.");

    public static readonly RunTimeCheck CredentialIsConnection = new("Vendor calls",
        "A credential's connection is named by the credential itself, which a billed send's record and the call's span would keep. "
        + "Fix: name the connection by the id the app keeps the credential under: ProviderCredential.Bearer(<yourConnectionId>, <yourToken>).");

    public static readonly RunTimeCheck CredentialPathUnplaced = new("Vendor calls",
        "{0} {1} sends {2}'s credential in the path, and its path doesn't name {{credential}} once, before any query: the key would go nowhere, or twice. "
        + "Fix: name the segment the vendor reads the key from in the action's path, once, ProviderRequest.Get($\"{{ProviderCredential.InPath}}/<your-path>\").WithCredential(ProviderCredential.Path(<yourConnectionId>, <yourKey>)).");

    public static readonly RunTimeCheck CredentialPlaceholderUnfilled = new("Vendor calls",
        "{0} {1}'s path names {{credential}}, and it's sent with no credential in the path to put there: the placeholder would reach the vendor as it's written. "
        + "Fix: send the key the vendor reads there as ProviderCredential.Path(<yourConnectionId>, <yourKey>), WithCredential(<yourCredential>); a segment that isn't a credential is written as it is.");

    public static readonly RunTimeCheck ExchangeHadNone = new("Vendor calls",
        "{0} {1}'s credential exchange answered success with no credential: there's nothing to authenticate the send with. "
        + "Fix: answer the connection's credential, ProviderCredential.Bearer(<yourConnectionId>, <yourToken>), or the failure that kept it from being had.");

    public static readonly RunTimeCheck CredentialChanged = new("Vendor calls",
        "{0} {1}'s per-call credential, in {2}, was changed by a handler of the provider's before it was sent: the vendor would authenticate another connection than its record names. "
        + "Fix: authenticate an action that sends a credential per call by its ProviderCredential alone; a handler of the provider's leaves {2} as the request carries it, and adds it only where it's missing.");

    public static readonly RunTimeCheck PrimaryPropagates = new("Vendor calls",
        "{0}'s primary handler is an HttpClientHandler, which writes the current trace and its baggage (a caller's among them) into every request to the vendor, "
        + "by .NET's propagator for the whole process, and can't be told not to for one client. "
        + "Fix: configure it as a SocketsHttpHandler, ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {{ <YourSettings> }}): "
        + "a client certificate goes in its SslOptions, a proxy in its Proxy.");

    public static readonly RunTimeCheck KeyHeaderSetByHand = new("Vendor calls",
        "{0} {1} sends its key in {2}, and was sent with that header set by WithHeader: a key has one value, the one it's held to. "
        + "Fix: send the key WithIdempotencyKey(...) alone.");

    public static readonly RunTimeCheck KeyQuerySetByHand = new("Vendor calls",
        "{0} {1} sends its key in the query's {2}, and was sent with {2} set by WithQuery or written into its path's query: a key has one value, the one it's held to. "
        + "Fix: take {2} off the path and WithQuery, and send the key WithIdempotencyKey(...) alone: Levee puts it in the query.");

    public static readonly RunTimeCheck KeyMemberInDocument = new("Vendor calls",
        "{0} {1} sends its key in its body's member {2}, and its body is a document's bytes or parts (ProviderContent), which has no member to carry it: every send would be a new act at the vendor. "
        + "Fix: send the key where the vendor reads it for an upload, [ProviderAction(\"{1}\", Acts.ByKey, KeyHeader = \"<Your-Key-Header>\")] or KeyQuery = \"<your_key_parameter>\".");

    public static readonly RunTimeCheck KeyMemberUnheld = new("Vendor calls",
        "{0} {1} sends its key in its body's member {2}, and its body {3}: the vendor holds it to the key it reads there, so every send would be a new act, or another's. "
        + "Fix: put the key the action is handed in the body's {2} too, as the wire names it, ProviderRequest.Post(\"<your-path>\", new <YourRequest>(<yourFields>, <yourSendId>)).WithIdempotencyKey(<yourSendId>).");

    public static readonly RunTimeCheck CredentialHeaderPropagated = new("Vendor calls",
        "{0}'s credential names {1}, a header .NET writes the current trace into, which Levee takes off every request before it leaves: the vendor would never read it. "
        + "Fix: name the header the vendor reads the credential from, ProviderCredential.Header(<yourConnectionId>, \"<Your-Header>\", <yourKey>).");

    public static readonly RunTimeCheck CredentialHeaderTwice = new("Vendor calls",
        "{0}'s credential names {1} twice: a header of the credential's has one value, the one it's held to. "
        + "Fix: name each header once, ProviderCredential.Headers(<yourConnectionId>, (\"<Your-Account-Header>\", <yourAccountId>), (\"<Your-Key-Header>\", <yourKey>)).");

    public static readonly RunTimeCheck CredentialInActionsPlace = new("Vendor calls",
        "{0} {1} sends {2}'s credential in {3}, where the action sends its {4}: the vendor would read one, and the record name the other. "
        + "Fix: send the credential where the vendor reads it, apart from the action's {4}; if the vendor reads its {4} there, name another place in [ProviderAction].");

    public static readonly RunTimeCheck KeyMissing = new("Vendor calls",
        "{0} {1} is held to its key, and was sent with none: every send of it (a retry, a job's, a run after a crash) would be a new act at the vendor. "
        + "Fix: send it WithIdempotencyKey(sendId), the send id taken from what the operation was asked (its job's input), the same on every run.");

    public static readonly RunTimeCheck TakenKeyOther = new("Vendor calls",
        "{0} {1} is held to its key, and the request its vendor's SDK built carries another in {2} than the key it's sent under: a key the SDK made per call is a new act on every run, and the send id itself isn't the key the vendor is sent. "
        + "Fix: hand the SDK the key its call is handed, <yourClient>.SendAsync<YourSdkResult>(async (key, t) => await <yourSdkCall>(key, t), <yourSendId>, ct), the send id taken from what the operation was asked.");

    public static readonly RunTimeCheck KeyUnexpected = new("Vendor calls",
        "{0} {1} acts {2}, and was sent with an idempotency key, which it has no place for. "
        + "Fix: if the vendor holds it to the key, declare it [ProviderAction(..., Acts.ByKey)]; otherwise send no key.");

    public static readonly RunTimeCheck SignedByAnUnmarkedMember = new("Vendor calls",
        "A send was signed by {0}.{1}, which isn't marked a secret, so it would print. Fix: mark it on the record, "
        + "[Credential] public sealed partial record {0}([property: Secret] string {1});");

    public static readonly RunTimeCheck SignedUnkeyedWrite = new("Vendor calls",
        "{0} {1} is signed and acts {2}: a signed write's webhook-id is the id the tenant deduplicates on, so it's the action's key, the same on "
        + "every send of one act. Fix: declare it [ProviderAction(\"{1}\", Acts.ByKey)] and send WithIdempotencyKey(<yourSendId>), the send id the "
        + "operation that decided to send made.");

    public static readonly RunTimeCheck SignedHeaderByHand = new("Vendor calls",
        "{0} {1} is signed, and was sent with {2} set by WithHeader: Levee sets each of a signed send's webhook-id, webhook-timestamp and "
        + "webhook-signature. Fix: take the WithHeader off; a write's webhook-id is its key, WithIdempotencyKey(<yourSendId>).");

    public static readonly RunTimeCheck ActsOutsideExternal = new("Vendor calls",
        "{0} {1} changes the vendor's state (Acts.{2}), and {3}: what an operation does outside the platform is declared in the catalog. "
        + "Fix: send it from the handler of an operation declared [Operation(..., Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]; "
        + "or, if it changes nothing at the vendor (a lookup, a quote), declare it [ProviderAction(..., Acts.Reads)].");
}

/// <summary>A typed client's actions, by the name of the method that sends as each: what a send is told by its caller's name.</summary>
internal static class ProviderActions<TClient>
{
    private static readonly Lazy<Dictionary<string, ProviderAction>> ByMethod = new(Declared);

    /// <summary>Every action declared once, checked as the client is registered rather than at its first send.</summary>
    public static void Check() => _ = ByMethod.Value;

    /// <summary>The names of the actions done once.</summary>
    public static IReadOnlyList<string> Once() => [.. ByMethod.Value.Values.Where(a => a.Acts == Acts.Once).Select(a => a.Name).Order(StringComparer.Ordinal)];

    /// <summary>The names of the actions held by the vendor to their key.</summary>
    public static IReadOnlyList<string> Keyed() => [.. ByMethod.Value.Values.Where(a => a.Acts == Acts.ByKey).Select(a => a.Name).Order(StringComparer.Ordinal)];

    /// <summary>The names of the actions whose answers are kept.</summary>
    public static IReadOnlyList<string> Kept() => [.. ByMethod.Value.Values.Where(a => a.Kept is not null).Select(a => a.Name).Order(StringComparer.Ordinal)];

    /// <summary>The names of the actions the vendor bills for.</summary>
    public static IReadOnlyList<string> Billed() => [.. ByMethod.Value.Values.Where(a => a.Billed).Select(a => a.Name).Order(StringComparer.Ordinal)];

    public static ProviderAction Find(string method) =>
        ByMethod.Value.TryGetValue(method, out var action)
            ? action
            : throw new InvalidOperationException(
                $"{(method.Length == 0 ? "A method" : method)} sends through ProviderClient<{typeof(TClient).Name}> but isn't one of {typeof(TClient).Name}'s actions: "
                + "mark it [ProviderAction(\"name\", Acts.Reads)], Acts.Idempotently, Acts.ByKey or Acts.Once, so what it does at the vendor is declared, once, where it's sent.");

    private static Dictionary<string, ProviderAction> Declared()
    {
        var declared = ProviderActionSet.Of(typeof(TClient))
            .Select(m => (Method: m.Name, Action: m.GetCustomAttribute<ProviderActionAttribute>(), Unrepeatable: m.IsDefined(typeof(UnrepeatableActionAttribute), inherit: false)))
            .ToList();
        if (declared.FirstOrDefault(d => string.IsNullOrWhiteSpace(d.Action!.Name)) is { Method: { } unnamed })
        {
            throw new InvalidOperationException($"{typeof(TClient).Name}.{unnamed}'s [ProviderAction] names no action.");
        }
        // A send finds its action by the name of the method it's in, and logs it by the action's: each names one.
        if (declared.GroupBy(d => d.Method).FirstOrDefault(g => g.Count() > 1) is { } overloaded)
        {
            throw new InvalidOperationException($"{typeof(TClient).Name} has {overloaded.Count()} actions named {overloaded.Key}: give each action a method of its own.");
        }
        if (declared.GroupBy(d => d.Action!.Name).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new InvalidOperationException($"{typeof(TClient).Name} declares the action '{twice.Key}' on {string.Join(" and ", twice.Select(d => d.Method))}: give each a name of its own.");
        }
        return declared.ToDictionary(d => d.Method, d => Of(d.Method, d.Action!, d.Unrepeatable), StringComparer.Ordinal);
    }

    private static ProviderAction Of(string method, ProviderActionAttribute declared, bool unrepeatable)
    {
        if (!Enum.IsDefined(declared.Acts))
        {
            throw new InvalidOperationException($"{typeof(TClient).Name}.{method}'s [ProviderAction] acts as {(int)declared.Acts}, which Acts doesn't name.");
        }
        (KeyPlace Place, string Property, string? Name)[] named =
            [(KeyPlace.Header, nameof(declared.KeyHeader), declared.KeyHeader), (KeyPlace.Query, nameof(declared.KeyQuery), declared.KeyQuery),
                (KeyPlace.Member, nameof(declared.KeyMember), declared.KeyMember)];
        var places = named.Where(p => p.Name is not null).ToList();
        if (declared.Acts == Acts.Once && places is [var marked, ..])
        {
            throw new InvalidOperationException(ProviderChecks.OnceKeyPlaced.Format(typeof(TClient).Name, method, $"{marked.Property} = \"{marked.Name}\"", marked.Property));
        }
        if (declared.Acts != Acts.ByKey && places is [var unkeyed, ..])
        {
            throw new InvalidOperationException(ProviderChecks.KeyHeaderUnkeyed.Format(typeof(TClient).Name, method, declared.Acts, $"{unkeyed.Property} = \"{unkeyed.Name}\"",
                unkeyed.Property));
        }
        if (places.FirstOrDefault(p => string.IsNullOrWhiteSpace(p.Name)) is { Property: { } blank })
        {
            throw new InvalidOperationException($"{typeof(TClient).Name}.{method}'s [ProviderAction] names an empty {blank}.");
        }
        if (places.Count > 1)
        {
            throw new InvalidOperationException(ProviderChecks.KeyPlacedTwice.Format(typeof(TClient).Name, method, string.Join(" and ", places.Select(p => p.Property))));
        }
        if (declared.SendIdHeader is { } sendId)
        {
            if (string.IsNullOrWhiteSpace(sendId))
            {
                throw new InvalidOperationException($"{typeof(TClient).Name}.{method}'s [ProviderAction] names an empty send id header.");
            }
            if (!declared.Billed)
            {
                throw new InvalidOperationException(ProviderChecks.SendIdHeaderUnbilled.Format(typeof(TClient).Name, method, sendId));
            }
        }
        ActionKey? key = declared.Acts != Acts.ByKey ? null
            : places is [var one] ? new(one.Place, one.Name!)
            : new(KeyPlace.Header, ProviderAction.StandardKeyHeader);
        if (key is { Place: KeyPlace.Header, Name: var header })
        {
            if (declared.SendIdHeader is { } both && string.Equals(both, header, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(ProviderChecks.SendIdHeaderIsTheKeys.Format(typeof(TClient).Name, method, both));
            }
            if (TransportEdge.Propagated(header))
            {
                throw new InvalidOperationException(ProviderChecks.KeyHeaderPropagated.Format(typeof(TClient).Name, method, header));
            }
        }
        if (declared.ReadsWhoConsented && declared.Acts != Acts.Reads)
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.IdentityNotARead.Format(typeof(TClient).Name, method, declared.Acts));
        }
        if (declared.Keeps && declared.Acts != Acts.Reads)
        {
            throw new InvalidOperationException(KeptChecks.KeptChange.Format(typeof(TClient).Name, method, declared.Acts));
        }
        if (!declared.Keeps && (declared.KeepsAcrossScopes || declared.KeepsVersion != 0))
        {
            throw new InvalidOperationException(KeptChecks.KeptUndeclared.Format(typeof(TClient).Name, method,
                declared.KeepsAcrossScopes ? nameof(declared.KeepsAcrossScopes) : nameof(declared.KeepsVersion)));
        }
        if (declared.Keeps && declared.ReadsWhoConsented)
        {
            throw new InvalidOperationException(KeptChecks.KeptWhoConsented.Format(typeof(TClient).Name, method));
        }
        return new(declared.Name, declared.Acts, key, declared.Billed, declared.SendIdHeader)
        {
            Unrepeatable = unrepeatable,
            ReadsWhoConsented = declared.ReadsWhoConsented,
            Kept = declared.Keeps ? new KeptAction(declared.KeepsAcrossScopes, declared.KeepsVersion) : null,
        };
    }
}

/// <summary>Standard Webhooks' headers, which a signed send's signature takes: none the action sets itself.</summary>
internal static class Signing
{
    public const string Id = "webhook-id";

    public const string Timestamp = "webhook-timestamp";

    public const string Signature = "webhook-signature";

    public static bool Reserved(string header) => IsId(header) || header.Equals(Timestamp, StringComparison.OrdinalIgnoreCase)
        || header.Equals(Signature, StringComparison.OrdinalIgnoreCase);

    public static bool IsId(string header) => header.Equals(Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <c>webhook-signature</c>'s value: <c>v1,</c> and the base64 HMAC-SHA256 of <c>id.timestamp.body</c> under each key (its
    /// bytes in base64), space apart, as <see cref="InboundSignatures.StandardWebhooks"/> verifies any one of.
    /// </summary>
    public static string Sign(string id, string timestamp, byte[] body, IEnumerable<string> keys)
    {
        var signing = System.Text.Encoding.UTF8.GetBytes($"{id}.{timestamp}.");
        return string.Join(' ', keys.Select(key =>
        {
            var secret = Convert.FromBase64String(key);
            try
            {
                return $"v1,{Convert.ToBase64String(InboundSignatures.HmacSha256(secret, signing, body))}";
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret);
            }
        }));
    }
}
