using System.Text.Json.Serialization;

namespace Levee.Http;

/// <summary>
/// On a typed provider client: the vendor it speaks for, by the name its calls are logged and traced under, and how the
/// vendor names members on the wire. The class is the vendor's API as the vendor writes it (its records and actions): it
/// takes <see cref="ProviderClient{TClient}"/> of itself, is registered with
/// <see cref="LeveeProviderServiceCollectionExtensions.AddLeveeProvider{TClient}"/>, and the adapter that takes it maps its
/// records into the app's own types, so none of the vendor's leaves the adapter.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("A vendor's API over HTTP",
    Shape = "In the Adapter project, a class marked [Provider(\"name\")] taking ProviderClient<itself>, each action a method marked [ProviderAction] by its effect at the vendor (Acts.Reads, Idempotently, ByKey or Once), its records mapped into the app's types. Never its own HttpClient.",
    Index = "a `[Provider(\"name\")]` class taking `ProviderClient<itself>`",
    Doc = "docs/providers.md#The typed client")]
[Brief("A vendor reached only by its SDK (AWS's, one that takes an HttpClient)",
    Shape = "Hand the SDK <client>.Transport() (its HttpClient argument, or from its HttpClientFactory), its retries off; each SDK call in an action, <client>.SendAsync<T>(async t => await <sdkCall>(t), ct), keyed SendAsync<T>(async (key, t) => await <sdkCall>(key, t), sendId, ct), done once (Acts.Once: no key at the vendor, as Amazon SES) SendAsync<T>(async t => await <sdkCall>(t), sendId, ct => <landedRead>, ct).",
    Index = "`ProviderClient<T>.Transport()` handed to the SDK, each SDK call in an action",
    Doc = "docs/providers.md#A vendor reached by its SDK")]
[Brief("A vendor's emulator or local server on a developer's machine (Dev = DevUses.Local)",
    Shape = "https, under a development CA the provider's own SocketsHttpHandler trusts (SslOptions.CertificateChainPolicy, CustomRootTrust) where the app's [AdapterSetup] registers it, the CA and the stand-in's address in appsettings.Development.json alone. Never http, nor trust widened beyond the provider's own client.",
    Index = "a provider's local server (`DevUses.Local`): https under a development CA its handler trusts",
    Doc = "docs/connections.md#Where it's opened")]
public sealed class ProviderAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    /// <summary>The vendor's naming of members (snake_case, say) where a record's <c>[JsonPropertyName]</c> doesn't say; camelCase when unset.</summary>
    public JsonKnownNamingPolicy Naming { get; set; }

    /// <summary>
    /// The provider is another Levee platform, its client written by <c>dotnet levee connect</c>: its wire is the contract's
    /// (each operation posted by its name under the platform's operations path), so its actions read what an operation answers
    /// with <see cref="ProviderReply.Answer{T}"/> and <see cref="ProviderReply.Items{T}"/>. Its registered address is where the
    /// platform serves its operations; one with no path of its own means <c>/ops</c> there. Never with <see cref="Naming"/>.
    /// </summary>
    public bool Platform { get; set; }

    /// <summary>
    /// What its sends reach in Development: unset, the stand-in its adapter declares (<see cref="StandInAttribute"/>), so a
    /// handler holds no branch on the environment and a reader sees the difference here.
    /// </summary>
    public DevUses Dev { get; set; }

    /// <summary>Why Development reaches the real vendor (<see cref="DevUses.Real"/>): what no stand-in, sandbox or emulator gives.</summary>
    public string? Because { get; set; }
}

/// <summary>
/// What a provider's sends reach in Development (<see cref="ProviderAttribute.Dev"/>), and in a test Host run as Development.
/// Every choice sends through the provider's whole pipeline (its timeouts, retries, once markers, billed records and logs):
/// only the wire differs. Never anywhere else: outside Development every provider reaches its vendor.
/// </summary>
[Brief("What a provider uses in development (no if (IsDevelopment()) in a handler)",
    Shape = "[Provider(\"name\")] with a stand-in, [StandIn(typeof(<YourApi>))] internal sealed class <YourApi>StandIn : I<YourApi>StandIn, one member per action but a delivery ([Delivers], captured, never stood in); or [Provider(\"name\", Dev = DevUses.Sandbox)], Local, Off, Drop (every action Unit), Real with Because = \"<why>\". Per run: dotnet levee dev --real|--off|--record <provider>, --scenario <provider>=<name>.",
    Index = "`[StandIn(typeof(YourApi))]` implementing the generated `IYourApiStandIn`, or `[Provider(..., Dev = DevUses.X)]`",
    Doc = "docs/providers.md#In development")]
public enum DevUses
{
    /// <summary>The stand-in its adapter declares (<see cref="StandInAttribute"/>), answering at the wire: what <see cref="ProviderAttribute.Dev"/> unset means.</summary>
    StandIn = 1,

    /// <summary>The vendor's own test environment, which the app's Development settings point the provider at.</summary>
    Sandbox,

    /// <summary>An emulator the dev stack runs (MinIO, LocalStack, Azurite), which the app's Development settings point the provider at.</summary>
    Local,

    /// <summary>The vendor itself, with a developer's credential: said why (<see cref="ProviderAttribute.Because"/>).</summary>
    Real,

    /// <summary>
    /// Unavailable: every attempt answered as the vendor down (a 503), so the app's handling of an outage runs, retries
    /// included. The outage drill a run can choose for any provider (<c>dotnet levee dev --off &lt;provider&gt;</c>).
    /// </summary>
    Off,

    /// <summary>
    /// Fire-and-forget (a marketing pixel): every action answered as sent, nothing sent, and logged as dropped with what it
    /// would have sent, its secrets left out. For a provider whose every action answers nothing (<c>Unit</c>); unlike
    /// <see cref="Off"/>, which fails, the caller sees success.
    /// </summary>
    Drop,
}

/// <summary>
/// On the class that answers for <see cref="Provider"/>'s vendor in Development: it implements the interface Levee generates
/// beside the provider (<c>I&lt;YourApi&gt;StandIn</c>), one member per action but a delivery (<see cref="DeliversAttribute"/>,
/// captured instead), so an action without an answer doesn't build. Each answer goes back through the provider's pipeline
/// as the vendor's would. Registered by its project's generated
/// registration; named by <see cref="Scenario"/>, an alternative a run chooses (<c>dotnet levee dev --scenario &lt;provider&gt;=&lt;name&gt;</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class StandInAttribute(Type provider) : Attribute
{
    public Type Provider { get; } = provider;

    /// <summary>The scenario it answers as, chosen per run; unset, the provider's stand-in every run uses unless one is chosen.</summary>
    public string? Scenario { get; set; }
}

/// <summary>
/// On a method of a typed provider client: one of the vendor's actions, and what it does at the vendor. Every action is sent
/// again, by Levee's retries, a job's, a process's next run, or a run after a crash, since each of them runs at least once,
/// so what an action does is something a repeat does nothing twice to, or, where the vendor holds it to nothing, is held to
/// one send by a marker of Levee's (<see cref="Acts.Once"/>). The method that sends is the action it sends as: no call
/// restates it.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
[Brief("A vendor call that's billed per request, and a record of each for its invoice",
    Shape = "[ProviderAction(..., Billed = true)] (SendIdHeader = \"...\" for a request id), sent only from an operation's handler or a process's long step. Tests: AddLeveeBilledSendRecorder() (Levee.Testing), its Sends; a pipeline test's AddLeveeVendorWire(\"<provider>\"), LeveePostgres.BilledSendsAsync(tenant). No record or SQL of the app's.",
    Index = "`[ProviderAction(..., Billed = true)]`, recorded before it leaves",
    Doc = "docs/providers.md#A send the vendor bills for")]
[Brief("A vendor call that acts once per send the app decides on (a charge each billing period, a message per event)",
    Shape = "[ProviderAction(\"name\", Acts.ByKey)], keyed by a send id it takes as a [SendId] parameter: WithIdempotencyKey(sendId). It names each distinct send the app means: give each intended send its own stable key, made of what durably names it (the subscription and its billing period, the id of the event that calls for a message) and copied into the input of the job that sends by the operation that decides to send, so every rerun of one send repeats it; context.NewId() only in an operation that runs once, held by an idempotency key (its caller's, or the one a process's step sends it under); the entity's id alone only for an action meant once per entity, ever.",
    Index = "`[ProviderAction(\"name\", Acts.ByKey)]` keyed `WithIdempotencyKey(sendId)`: each intended send its own stable key in the job's input (the subscription and its billing period, the event's id); the entity's id alone only for an action meant once per entity, ever",
    Doc = "docs/providers.md#What a key names")]
[Brief("A vendor taking an idempotency key in the query or the body, not a header",
    Shape = "[ProviderAction(\"name\", Acts.ByKey, KeyQuery = \"<your_key_parameter>\")] or KeyMember = \"<your_key_member>\" (the body's top-level member, as the wire names it), keyed WithIdempotencyKey(sendId). Never the key by WithQuery, in the path, or a body not carrying it.",
    Index = "`[ProviderAction(..., Acts.ByKey, KeyQuery = \"...\")]` or `KeyMember = \"...\"`",
    Doc = "docs/providers.md#Where the key goes")]
[Brief("A paid or slow vendor lookup kept for as long as its answer stays true (a valuation, a registry entry)",
    Shape = "[ProviderAction(\"name\", Acts.Reads, Keeps = true)] (KeepsAcrossScopes = true to share one row's answer across scopes), sent <yourClient>.SendAsync(<yourRequest>, static reply => reply.Status switch { HttpStatusCode.OK => reply.Read<YourRecord>().KeepFor(<yourTime>), HttpStatusCode.NotFound => reply.KeepFor<YourRecord?>(null, <yourTime>), _ => reply.Unexpected() }, ct), its credential the provider's own or sealed on the connection; request.Fresh() to ask again, ForgetAsync(credential, ct) or ForgetAsync(nameof(<YourAction>), <yourRequest>, ct) from a write. Never a cache or a table of the app's.",
    Index = "`[ProviderAction(..., Acts.Reads, Keeps = true)]`, each answer `KeepFor(time)`",
    Doc = "docs/providers.md#A vendor's answer kept")]
public sealed class ProviderActionAttribute(string name, Acts acts) : Attribute
{
    public string Name { get; } = name;

    public Acts Acts { get; } = acts;

    /// <summary>
    /// The header an <see cref="Acts.ByKey"/> action sends its key in, when the vendor doesn't take the IETF's
    /// <c>Idempotency-Key</c>. Not for any other action, which sends none; one place of the three.
    /// </summary>
    public string? KeyHeader { get; set; }

    /// <summary>
    /// The query parameter an <see cref="Acts.ByKey"/> action sends its key in, where the vendor reads it there:
    /// <see cref="ProviderRequest.WithIdempotencyKey"/> adds it, and nothing else may name it. One place of the three.
    /// </summary>
    public string? KeyQuery { get; set; }

    /// <summary>
    /// The top-level member of its body, as the wire names it, an <see cref="Acts.ByKey"/> action's key is in, where the
    /// vendor reads it there: the body carries the send id <see cref="ProviderRequest.WithIdempotencyKey"/> is handed, Levee
    /// writes the vendor's key in its place, and every attempt sends that body. One place of the three.
    /// </summary>
    public string? KeyMember { get; set; }

    /// <summary>
    /// The vendor charges for every send it receives (a lookup billed per call), whatever the action does. Each send is
    /// recorded before it leaves, in a transaction of its own, and its outcome after (<see cref="IBilledSends"/>); Levee's
    /// retries send it again only after an attempt that failed before the wire (a provider's handler), since each one handed
    /// to the wire may have been a charge.
    /// </summary>
    public bool Billed { get; set; }

    /// <summary>
    /// The header a <see cref="Billed"/> action sends its send id in (<c>X-Request-Id</c>, say), when the vendor takes one and
    /// names it on its invoice or its logs: the id its record is kept under, so the two are matched. Not for an action that
    /// isn't billed.
    /// </summary>
    public string? SendIdHeader { get; set; }

    /// <summary>
    /// A read of who consented (the vendor's account, its user info) that a consent waiting for the app's decision is sent
    /// with, once, before the app confirms it: <c>ProviderCredential.Pending(pending)</c> goes to actions so marked alone,
    /// <see cref="Acts.Reads"/> ones, of the grant's own provider or one sharing it, each sent once.
    /// </summary>
    public bool ReadsWhoConsented { get; set; }

    /// <summary>
    /// A read whose answer is kept for the time its reply decides (<see cref="ProviderReply.KeepFor{T}(T, TimeSpan)"/>), so asking
    /// again sends nothing, whatever has been written since: looked up at the send, after the call's admission and every hold of
    /// the send's, keyed by the scope, the holder, the credential's row (never its secret), the action and the request, and kept
    /// sealed in the app's shared store. Only an <see cref="Acts.Reads"/> action, sent with the provider's own credential or one
    /// sealed on a row.
    /// </summary>
    public bool Keeps { get; set; }

    /// <summary>
    /// A kept answer shared by every scope sending with the same credential row (the provider's own: every scope), its holder
    /// still apart: whether the vendor's terms allow one account's answer to be handed to every tenant using it is the app's
    /// to read in its contract. Only with <see cref="Keeps"/>.
    /// </summary>
    public bool KeepsAcrossScopes { get; set; }

    /// <summary>
    /// Moves every key the action's answers are kept under: raised when its read maps the vendor's reply differently and the
    /// record it keeps hasn't changed (a changed record or converter moves them itself). Only with <see cref="Keeps"/>.
    /// </summary>
    public int KeepsVersion { get; set; }
}

/// <summary>
/// What a vendor's action does there, so why sending it again does nothing twice. Only <see cref="Reads"/> is sent outside
/// the handler of an operation declaring <see cref="Effects.External"/>: the others change the vendor's state, which is what
/// that declaration says of an operation.
/// </summary>
public enum Acts
{
    /// <summary>Changes nothing at the vendor (a lookup, a quote, a translation): sent again, it reads again.</summary>
    Reads,

    /// <summary>
    /// Changes the vendor's state to the same state however often it's sent (an upsert by the caller's id, a delete by id).
    /// Sent only from an operation declaring <see cref="Effects.External"/>.
    /// </summary>
    Idempotently,

    /// <summary>
    /// Changes the vendor's state, held by the vendor to the idempotency key it carries, made of its send id
    /// (<see cref="ProviderRequest.WithIdempotencyKey"/>) and the operation's scope, so every send of it, from every run,
    /// carries the same key and the vendor acts once, and two tenants' equal send ids are two keys. The send id names one
    /// send the app means: one the operation that decided to send made and kept, since two sends about one thing are two
    /// acts. Sent only from an operation declaring <see cref="Effects.External"/>.
    /// </summary>
    ByKey,

    /// <summary>
    /// Changes the vendor's state, and the vendor holds it to no key (a message, a call to a legacy API): Levee holds it to one
    /// send per key instead, a marker committed before anything leaves. A run that finds the marker sends nothing until a read
    /// of the vendor's (the landed callback) says the earlier send landed, which it answers, or is absent, which sends it
    /// again; sent with <c>SendAsync(request.WithIdempotencyKey(sendId), landed, ct)</c>, the key on the marker alone. Sent
    /// only from an operation declaring <see cref="Effects.External"/>.
    /// </summary>
    Once,
}
