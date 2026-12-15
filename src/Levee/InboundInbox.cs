using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>A source as registered: its name, its type, its options, and how its record is read and its hook called.</summary>
internal sealed class InboundSource(string name, Type type, Type record, InboundOptions options,
    Func<IServiceProvider, InboundEnvelope, InboundMaterial, DateTimeOffset, bool>? verify,
    Func<IServiceProvider, InboundEnvelope, string?>? eventId,
    Func<IServiceProvider, ReadOnlyMemory<byte>, InboundDelivery, InboundSender, CancellationToken, (Task<Result<Unit>>? Delivering, string? Unreadable)> deliver,
    Func<IServiceProvider, InboundPoll, CancellationToken, Task<Result<PolledPage>>>? poll)
{
    public string Name { get; } = name;

    public Type Type { get; } = type;

    public Type Record { get; } = record;

    public InboundOptions Options { get; } = options;

    /// <summary>Whether a webhook reaches it: a source that verifies, whose connection is the app's or a root with a key.</summary>
    public bool Webhook => verify is not null && (Options.Connect is not null || Options.Roots.Any(r => !r.Keyless));

    /// <summary>
    /// The root a webhook's route resolves its connection in: the one <paramref name="name"/> names, or, unnamed, the source's one
    /// root with a key; null for a source from settings, or a name it doesn't give a root with a key.
    /// </summary>
    public InboundRoot? WebhookRoot(string? name) => name is null
        ? Options.Roots.Where(r => !r.Keyless).ToList() is [var only] ? only : null
        : Options.Roots.FirstOrDefault(r => r.Name == name && !r.Keyless);

    /// <summary>The root a poll job names: by its name, or, unnamed, the source's only root; null when there's no such root.</summary>
    public InboundRoot? PolledRoot(string? name) => name is null ? Options.Root : Options.Roots.FirstOrDefault(r => r.Name == name);

    public bool Verify(IServiceProvider services, InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => verify!(services, envelope, material, now);

    public string? EventId(IServiceProvider services, InboundEnvelope envelope) => eventId!(services, envelope);

    /// <summary>One poll of a connection, its records written as a webhook's body would be.</summary>
    public Task<Result<PolledPage>> PollAsync(IServiceProvider services, InboundPoll polled, CancellationToken ct) => poll!(services, polled, ct);

    private static readonly SystemPrincipal Reader = new("levee.inbound");

    /// <summary>
    /// The connection the route named: the app's own <see cref="InboundOptions.Connect"/>, or the row of <paramref name="root"/>
    /// Levee reads, in a read-only transaction of its own as the platform, one snapshot throughout; its keys opened only when
    /// <paramref name="accepting"/>, and required only when <paramref name="keyed"/> (a webhook's). A root held by holder is read in
    /// two: found reaching every holder, its keys never opened there, then read again and opened holding only its row's holder,
    /// bound as it was found or no connection. Null when there's none; a throw when it can't be read now.
    /// </summary>
    public async Task<Connected?> ConnectAsync(IServiceProvider services, Dispatcher dispatcher, string connection, InboundRoot? root, bool accepting, bool keyed,
        CancellationToken ct)
    {
        if (Options.Connect is { } connect)
        {
            return await connect(services, connection, ct) is { } found ? new Connected(found.Caller, found.Binding, found.Material, Owned: false) : null;
        }
        // Its key, as the seal and the namespace are bound to it: any other spelling of the route is no connection.
        if (root is null || !Guid.TryParseExact(connection, "D", out var key))
        {
            return null;
        }
        var (held, read) = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true), Reader, "a vendor's connection", async (unit, token) =>
            await Roots(unit, root).HeldAsync(Name, root, fresh: false, token)
                ? (true, null)
                : (false, await Roots(unit, root).ReadAsync(Name, root, key, accepting, keyed, locking: false, token)), ct);
        if (held)
        {
            read = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { EveryHolder = true }, Reader, "a vendor's connection", (unit, token) =>
                Roots(unit, root).ReadAsync(Name, root, key, accepting: false, keyed, locking: false, token), ct);
            if (accepting && read is { Binding: var found })
            {
                var opening = found.Holder is { } holder ? new WorkScope(found.Scope!, ReadOnly: true) { Holder = holder } : new WorkScope(null, ReadOnly: true);
                // Moved, reassigned or given a holder since it was found: not the connection that was, and nothing of it opened.
                read = await dispatcher.InUnitAsync(opening, Reader, "a vendor's connection", (unit, token) =>
                    Roots(unit, root).ReadAsync(Name, root, key, accepting: true, keyed, locking: false, token, expected: found), ct);
            }
        }
        return read is null ? null : read with { Root = root, Key = key };
    }

    /// <summary>
    /// The connection a kept delivery was accepted for, read as it's processed: from settings, or the row of the root its kept
    /// namespace begins with, so a Guid two roots' tables hold is never read from the other; found reaching every holder where
    /// <paramref name="kept"/> binds one, as it was accepted. A namespace no root here begins with (a Host whose configuration
    /// hasn't the root yet) is unrooted, so its attempt is left for one that has.
    /// </summary>
    public async Task<(Connected? Connected, bool Unrooted)> ConnectKeptAsync(IServiceProvider services, Dispatcher dispatcher, string connection, InboundBinding kept,
        bool keyed, CancellationToken ct)
    {
        if (Options.Connect is not null)
        {
            return (await ConnectAsync(services, dispatcher, connection, null, accepting: false, keyed, ct), false);
        }
        if (!Guid.TryParseExact(connection, "D", out var key))
        {
            return (null, false);
        }
        return await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { EveryHolder = kept.Holder is not null }, Reader, "a vendor's connection", async (unit, token) =>
        {
            foreach (var root in Options.Roots)
            {
                if (kept.Namespace.StartsWith($"{await Roots(unit, root).RowAsync(Name, root, token)}/{key:D}@", StringComparison.Ordinal))
                {
                    return (await Roots(unit, root).ReadAsync(Name, root, key, accepting: false, keyed, locking: false, token) is { } read ? read with { Root = root, Key = key } : null,
                        false);
                }
            }
            return ((Connected?)null, true);
        }, ct);
    }

    private IInboundRoots Roots(IServiceProvider unit, InboundRoot root) =>
        unit.GetService<IInboundRoots>() ?? throw new InvalidOperationException(InboundChecks.RootUnstored.Format(Name, root.Type.Name));

    /// <summary>
    /// The hook, its record read from <paramref name="body"/>; or, when the body doesn't read as the record, why, in words that
    /// carry none of its values: a delivery's payload is sealed, and what's said of it is logged and kept in the clear.
    /// </summary>
    public (Task<Result<Unit>>? Delivering, string? Unreadable) Deliver(IServiceProvider services, ReadOnlyMemory<byte> body, InboundDelivery delivery, InboundSender send,
        CancellationToken ct) => deliver(services, body, delivery, send, ct);

    public static InboundSource Of<TSource, TRecord>(string name, InboundOptions options)
        where TSource : class, IInboundHook<TRecord>
        where TRecord : class
    {
        var json = new System.Text.Json.JsonSerializerOptions(LeveeJson.Answers)
        {
            PropertyNamingPolicy = Naming(options.Naming),
        };
        var verifies = typeof(IInboundSource<TRecord>).IsAssignableFrom(typeof(TSource));
        return new(name, typeof(TSource), typeof(TRecord), options,
            verifies ? (services, envelope, material, now) => ((IInboundSource<TRecord>)services.GetRequiredService<TSource>()).Verify(envelope, material, now) : null,
            verifies ? (services, envelope) => ((IInboundSource<TRecord>)services.GetRequiredService<TSource>()).EventId(envelope) : null,
            (services, body, delivery, send, ct) =>
            {
                TRecord? record;
                try
                {
                    record = System.Text.Json.JsonSerializer.Deserialize<TRecord>(body.Span, json);
                }
                catch (System.Text.Json.JsonException e)
                {
                    return (null, Unreadable(body.Span, e, json, typeof(TRecord)));
                }
                return record is null ? (null, "it's JSON null") : (services.GetRequiredService<TSource>().DeliverAsync(record, delivery, send, ct), null);
            },
            options.Poll is { Type: var poller } ? async (services, polled, ct) =>
            {
                var page = await ((IInboundPoll<TRecord>)services.GetRequiredService(poller)).PollAsync(polled, ct);
                // Written as the webhook's body is read back, so the hook reads a polled record as it reads a delivered one.
                return page.IsSuccess
                    ? Result<PolledPage>.Success(new PolledPage([.. page.Value.Events.Select(e => (e.EventId, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(e.Record, json)))], page.Value.Cursor))
                    : page.Error;
            } : null);
    }

    // Said from the record's contract and the body's shape, never the serializer's message, which a converter may fill with
    // what it couldn't read; the body's own names (a map's keys) aren't repeated either.
    private static string Unreadable(ReadOnlySpan<byte> body, System.Text.Json.JsonException e, System.Text.Json.JsonSerializerOptions json, Type record)
    {
        System.Text.Json.JsonDocument document;
        try
        {
            document = System.Text.Json.JsonDocument.Parse(body.ToArray());
        }
        catch (System.Text.Json.JsonException)
        {
            return "it isn't JSON";
        }
        using (document)
        {
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return "it isn't a JSON object";
            }
            var contract = json.GetTypeInfo(record).Properties;
            var present = document.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(json.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            var missing = contract.Where(p => (p.IsRequired || (json.RespectRequiredConstructorParameters && p.AssociatedParameter is { HasDefaultValue: false })) && !present.Contains(p.Name))
                .Select(p => p.Name).ToList();
            if (missing.Count > 0)
            {
                return $"it lacks {string.Join(", ", missing)}";
            }
            return contract.FirstOrDefault(p => e.Path == $"$.{p.Name}") is { } member
                ? $"its {member.Name} didn't read as {member.PropertyType.Name}"
                : $"a value didn't read (line {(e.LineNumber ?? 0) + 1}, byte {(e.BytePositionInLine ?? 0) + 1})";
        }
    }

    private static System.Text.Json.JsonNamingPolicy? Naming(System.Text.Json.Serialization.JsonKnownNamingPolicy naming) => naming switch
    {
        System.Text.Json.Serialization.JsonKnownNamingPolicy.SnakeCaseLower => System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
        System.Text.Json.Serialization.JsonKnownNamingPolicy.SnakeCaseUpper => System.Text.Json.JsonNamingPolicy.SnakeCaseUpper,
        System.Text.Json.Serialization.JsonKnownNamingPolicy.KebabCaseLower => System.Text.Json.JsonNamingPolicy.KebabCaseLower,
        System.Text.Json.Serialization.JsonKnownNamingPolicy.KebabCaseUpper => System.Text.Json.JsonNamingPolicy.KebabCaseUpper,
        _ => System.Text.Json.JsonNamingPolicy.CamelCase,
    };
}

/// <summary>A poll's page, each record written as a webhook's body is, and the cursor the next poll starts from.</summary>
internal sealed record PolledPage(IReadOnlyList<(string EventId, byte[] Body)> Events, string? Cursor);

/// <summary>What the vendor is answered.</summary>
internal enum InboundAnswer
{
    Accepted,
    Duplicate,
    Unknown,
    Unverified,
    Unavailable,
}

internal static class InboundChecks
{
    private const string Area = "Inbound";

    public static readonly StartupCheck Uncomposed = new(Area,
        "The inbound sources {0} are registered, and the app doesn't compose Levee's inbound module, so nothing would keep, poll or process their deliveries. "
        + "Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include=\"Levee.Inbound\" />, "
        + "and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");

    public static readonly RunTimeCheck DeliveriesUncomposed = new(Area,
        "A vendor's deliveries were {0}, and the app doesn't compose Levee's inbound module, so there are none to reach. "
        + "Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include=\"Levee.Inbound\" />, "
        + "and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");

    public static readonly RunTimeCheck NoConnect = new(Area,
        "The inbound source {0} has no Connect: nothing reads the connection a delivery names. "
        + "Fix: o.ConnectFrom<<YourRoot>, <YourWebhookKey>>([r => r.<YourKeySlot>], k => k.<YourSecret>), for a webhook key the connection's root keeps sealed; "
        + "or o.Connect = (services, connection, ct) => ..., for one the app's settings hold; "
        + "or o.PollFrom<<YourRoot>>(where: r => r.<YourEnabled>) with o.PolledBy<<YourPoll>>(<YourInterval>), for a vendor with no webhook.");

    public static readonly RunTimeCheck ConnectTwice = new(Area,
        "The inbound source {0} names its connection twice (Connect beside a root, or one root type twice): a delivery would be read as two connections. "
        + "Fix: ConnectFrom alone, for a webhook key the connection's root keeps sealed, with PolledBy beside it to poll it too; "
        + "PollFrom alone, for a vendor with no webhook; Connect alone, for one the app's settings hold; each root type once.");

    public static readonly RunTimeCheck RootUnnamed = new(Area,
        "The inbound source {0} connects from several roots ({1}), and {2} isn't named: a poll, a hook and a webhook's route say which root a connection is by its name. "
        + "Fix: name each root, o.ConnectFrom<<YourRoot>, <YourWebhookKey>>(\"<your-root>\", [r => r.<YourKeySlot>], k => k.<YourSecret>) or o.PollFrom<<YourRoot>>(\"<your-root>\", where: r => r.<YourEnabled>).");

    public static readonly RunTimeCheck RootNamedTwice = new(Area,
        "The inbound source {0} names two of its roots alike, or one blank ({1}): a poll, a hook and a webhook's route would read one as the other. "
        + "Fix: give each root a name of its own, o.PollFrom<<YourRoot>>(\"<your-root>\", where: r => r.<YourEnabled>).");

    public static readonly RunTimeCheck ChildNotAProperty = new(Area,
        "The inbound source {0}'s PolledPer names {1}, which isn't one of {2}'s own properties: Levee reads a child's root key, name and age from its row's columns. "
        + "Fix: name each property itself, o.PolledPer<<YourRoot>, {2}>(c => c.<YourRootKey>, c => c.<YourVendorName>).");

    public static readonly RunTimeCheck ChildOfNoRoot = new(Area,
        "The inbound source {0} polls {1} per child of {2}, which isn't one of its roots: a child is polled as its root's connection. "
        + "Fix: connect from {2} beside PolledPer, o.PollFrom<{2}>(\"<your-root>\", where: r => r.<YourEnabled>), or name the root it's under, o.PolledPer<<YourRoot>, {1}>(c => c.<YourRootKey>, c => c.<YourVendorName>).");

    public static readonly RunTimeCheck ChildTwice = new(Area,
        "The inbound source {0} names {1}'s children twice: each root is polled per one kind of child. "
        + "Fix: one o.PolledPer<{1}, <YourChild>>(c => c.<YourRootKey>, c => c.<YourVendorName>, where: c => c.<YourEnabled>) per root.");

    public static readonly RunTimeCheck ChildUnpolled = new(Area,
        "The inbound source {0} names {1} as children to poll, but no poll: nothing would read them. "
        + "Fix: o.PolledBy<<YourPoll>>(<YourInterval>) beside PolledPer, <YourPoll> an IInboundPoll<TRecord> of the source's record.");

    public static readonly RunTimeCheck AgedUnchilded = new(Area,
        "The inbound source {0} is polled by age (InboundCadence.ByAge), but {1} isn't polled per child with an age: nothing says how old its connection is. "
        + "Fix: o.PolledPer<{1}, <YourItem>>(i => i.<YourRootKey>, i => i.<YourVendorId>, where: i => !i.<YourSettled>, age: i => i.<YourSentAt>); "
        + "or poll it every so often, o.PolledBy<<YourPoll>>(<YourInterval>).");

    public static readonly RunTimeCheck HeldFromSeveral = new(Area,
        "The inbound source {0} is held open (HeldBy), but connects from several roots ({1}): its socket's adapter opens one root's credential. "
        + "Fix: hold it from one root, o.HoldFrom<<YourRoot>>(where: r => r.<YourEnabled>), and register a source of its own for another.");

    public static readonly RunTimeCheck WebhookUnverified = new(Area,
        "The inbound source {0} takes webhooks, but {1} is an IInboundHook<{2}>, not an IInboundSource<{2}>: nothing would verify or name a delivery. "
        + "Fix: implement IInboundSource<{2}> in {1} (EventId, Verify and DeliverAsync); or, for a vendor with no webhook, o.PollFrom<<YourRoot>>(where: r => r.<YourEnabled>) "
        + "with o.PolledBy<<YourPoll>>(<YourInterval>) in place of Connect or ConnectFrom.");

    public static readonly RunTimeCheck PolledByNothing = new(Area,
        "The inbound source {0} polls or holds from {1}, but names no poll and no socket: nothing would read its connections. "
        + "Fix: o.PolledBy<<YourPoll>>(<YourInterval>) beside PollFrom, <YourPoll> an IInboundPoll<TRecord> of the source's record; "
        + "or o.HeldBy<<YourSocketPort>>(<YourTerm>, \"<your-socket-queue>\") beside HoldFrom, for a vendor that pushes over a socket.");

    public static readonly RunTimeCheck HeldUnderParent = new(Area,
        "The inbound source {0} holds its connections open from {1}, whose table is isolated under a parent: its holder's credential is read as the connection, "
        + "and a parent's level reads only in a transaction that can't hold the holder's claim. Fix: hold it from a scope's, a partition's or the platform's root, "
        + "o.HoldFrom<<YourRoot>>(where: r => r.<YourEnabled>), its table isolated by EnableScopeIsolation, EnableScopePartitionIsolation or ShareAcrossScopes.");

    public static readonly RunTimeCheck HeldQueueShared = new(Area,
        "The inbound sources {0} and {1} share a queue between one's socket holders and the other's deliveries: each holder takes a worker for its term, "
        + "so the deliveries and their supervisor would wait behind it. Fix: give the holders a queue of their own, o.HeldBy<<YourSocketPort>>(<YourTerm>, \"<your-socket-queue>\"), "
        + "apart from every source's Queue.");

    public static readonly RunTimeCheck HeldFromSettings = new(Area,
        "The inbound source {0} is held open (HeldBy), but connects with Connect: a connection the app's settings hold has no row Levee claims, binds and fences its holder by. "
        + "Fix: connect from the connection's root, o.HoldFrom<<YourRoot>>(where: r => r.<YourEnabled>) beside HeldBy.");

    public static readonly RunTimeCheck HeldByBody = new(Area,
        "The inbound source {0} is held open, but tells deliveries apart by their body's hash (IdentifyByBody): a socket's envelope is named by the vendor's id for it, "
        + "so the one it sends again after a holder ends is the same delivery. Fix: drop IdentifyByBody, and name each envelope by the vendor's id in socket.AcceptAsync.");

    public static readonly RunTimeCheck HeldByUnmarked = new(Area,
        "The inbound source {0} is held by {1}, which isn't an interface marked [Port(RunsLong = true)] (and not Many): its adapter holds the vendor's socket for "
        + "minutes outside any transaction, as a long step, bound by the generated composition. "
        + "Fix: [Port(RunsLong = true)] public interface <YourSocketPort> : IInboundSocket; in Application, implemented by its adapter, and o.HeldBy<<YourSocketPort>>(<YourTerm>, \"<your-socket-queue>\").");

    public static readonly RunTimeCheck HeldOutOfBounds = new(Area,
        "The inbound source {0}'s held socket is out of bounds: its term from a minute to a day, and its holders on a queue named and apart from the source's Queue ({1}), "
        + "since each holder takes a worker for its term. Fix: o.HeldBy<{2}>(TimeSpan.FromHours(1), \"<your-socket-queue>\"), that queue worked with a worker for "
        + "each connection a node may hold.");

    public static readonly RunTimeCheck PollFromSettings = new(Area,
        "The inbound source {0} is polled, but connects with Connect: a connection the app's settings hold has no row Levee enumerates, binds and keeps a cursor for. "
        + "Fix: connect from the connection's root, o.ConnectFrom<<YourRoot>, <YourWebhookKey>>(...) beside PolledBy, or o.PollFrom<<YourRoot>>(where: ...) for a vendor with no webhook.");

    public static readonly RunTimeCheck PollByBody = new(Area,
        "The inbound source {0} is polled, but tells deliveries apart by their body's hash (IdentifyByBody): a polled event re-encoded wouldn't be the webhook's delivery it is. "
        + "Fix: name each event by the vendor's id, in EventId and in each InboundPolled, and drop IdentifyByBody; or poll a source that names its events.");

    public static readonly RunTimeCheck PollOfAnother = new(Area,
        "The inbound source {0} is polled by {1}, which isn't an IInboundPoll<{2}>: what it reads wouldn't be the source's record. "
        + "Fix: implement IInboundPoll<{2}> in {1}, its PollAsync answering an InboundPage<{2}>.");

    public static readonly RunTimeCheck PollWrites = new(Area,
        "{0} was sent from a vendor's poll, but it writes: a poll reads the vendor, and what it finds is kept and then processed. "
        + "Fix: send a read from PollAsync with poll.ReadAsync(...), and the write from the source's DeliverAsync with WriteAsync(step, ...).");

    public static readonly RunTimeCheck NotAWebhook = new(Area,
        "{0} is mapped as a webhook, but its source takes none: it polls a vendor with no webhook (PollFrom), or verifies nothing. "
        + "Fix: drop MapLeveeWebhook<{0}>, since its connections are polled; or connect it from its root's webhook key, o.ConnectFrom<<YourRoot>, <YourWebhookKey>>(...).");

    public static readonly RunTimeCheck RootKeyNotASlot = new(Area,
        "The inbound source {0}'s ConnectFrom names {1} as a webhook key, which isn't one of {3}'s own Sealed<{2}> properties, each once: Levee opens "
        + "the keys from the row's own columns, never a value computed from them. Fix: name each property itself, [r => r.<YourKeySlot>, r => r.<YourOtherKeySlot>].");

    public static readonly RunTimeCheck RootSecretNotAMember = new(Area,
        "The inbound source {0}'s ConnectFrom reads its key as {1}, which isn't one of {2}'s members: the key is read from the opened record by "
        + "name, never computed. Fix: name the member itself, k => k.<YourSecret>, one of {2}'s positional parameters.");

    public static readonly RunTimeCheck RootSecretNotSecret = new(Area,
        "The inbound source {0}'s ConnectFrom reads its key from {1}.{2}, which isn't [Secret]: what verifies a vendor's deliveries is never "
        + "printed, answered or audited. Fix: mark it, [property: Secret] string {2}, in {1}, the webhook key's own [Credential] record.");

    public static readonly RunTimeCheck RootAccountNotAProperty = new(Area,
        "The inbound source {0}'s ConnectFrom reads the vendor's account as {1}, which isn't one of {2}'s own properties: it's read from the "
        + "row's column, as the database holds it. Fix: name the property itself, account: r => r.<YourVendorAccount>.");

    public static readonly RunTimeCheck RootUnstored = new(Area,
        "The inbound source {0} connects from {1}, but no store of Levee's reads it here. Fix: AddLeveePostgres<<YourDbContext>>() in every Host "
        + "that accepts or processes its deliveries, its context mapping {1}.");

    public static readonly RunTimeCheck KeptUnrooted = new(Area,
        "The inbound source {0} kept a delivery for a root none of its roots here ({1}) is: this Host's configuration hasn't it yet, or it was removed. "
        + "It's tried again, its attempts counting, so a Host that has the root processes it. Fix: run every Host with the source's same roots; "
        + "a delivery whose attempts this spends is replayed once they do.");

    public static readonly RunTimeCheck KeyUnreachable = new(Area,
        "The inbound source {0}'s connection {1} couldn't open its webhook key: the key ring couldn't reach its key (its store, or what protects it, "
        + "didn't answer). The vendor is answered 503, so it tries again. Fix: keep the ring's key store and its protection (the KMS key, Key Vault) "
        + "reachable from every node that accepts deliveries.");

    public static readonly StartupCheck RootUnstoredAtStart = new(Area,
        "The inbound sources {0} connect from an aggregate root, but no store of Levee's reads it here, so none of their deliveries would be "
        + "accepted. Fix: AddLeveePostgres<<YourDbContext>>() in every Host that accepts or processes their deliveries, its context mapping each root.");

    public static readonly StartupCheck HeldPortUnbound = new(Area,
        "The inbound source {0} is held open by {1}, but no adapter of it is bound here, so no holder could run. Fix: reference the Adapter project whose "
        + "[Adapter(TakesCredentials = true)] class implements {1} where this Host composes, so its generated registration binds it.");

    public static readonly RunTimeCheck OutOfBounds = new(Area,
        "The inbound source {0}'s options are out of bounds: MaxAttempts and MaxBytes are 1 or more, Retain and ReplayFor longer than zero, Queue named, and a poll every second or longer. "
        + "Fix: set each within them, or leave it at its default.");

    public static readonly RunTimeCheck Twice = new(Area,
        "The inbound source {0} ({1}) is registered twice, by name or by type: a delivery would be kept under one and processed by the other. "
        + "Fix: register each source once, under a name of its own.");

    public static readonly RunTimeCheck WebhookUncomposed = new(Area,
        "{0} is mapped as a webhook, and the app doesn't compose Levee's inbound module, so nothing would keep its deliveries. "
        + "Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include=\"Levee.Inbound\" />, "
        + "and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");

    public static readonly RunTimeCheck NotRegistered = new(Area,
        "{0} is mapped as a webhook but isn't registered. Fix: AddLeveeInbound<{0}, TRecord>(name, o => o.Connect = ...) where the app composes.");

    public static readonly RunTimeCheck Unsealed = new(Area,
        "The inbound source {0} has nothing to seal a delivery with: Levee's jobs aren't composed here, or have no args protector. "
        + "Fix: reference the Oxbow.DataProtection package where the app composes, at the version of Oxbow Levee.Oxbow takes, and call AddLeveeOxbow(...).AddLeveeJobs().AddArgsEncryption(...), "
        + "over a key ring every node shares, in every Host that accepts or processes deliveries.");

    public static readonly RunTimeCheck ParentUnheld = new(Area,
        "The inbound source {0}'s connection is bound under the parent {2}, but its caller, a {1}, isn't held to that parent: its writes would run where nothing holds them. "
        + "Fix: make the connection's caller an IParentScopedPrincipal whose ParentKey is the binding's parent.");

    public static readonly RunTimeCheck PlatformNotSystem = new(Area,
        "The inbound source {0}'s connection is bound to the platform, but its caller, a {1}, isn't the system: a vendor account the platform holds acts for no tenant or member. "
        + "Fix: make the connection's caller a SystemPrincipal named for the vendor's account (new SystemPrincipal(\"<vendor account>\")), where the app composes.");

    public static readonly RunTimeCheck HolderUnbound = new(Area,
        "The inbound source {0}'s connection makes its caller a {1} holding {2}, and binds its deliveries to {3}: a delivery runs as the holder its root's row is held by, "
        + "and as none where there's none. Fix: connect a holder's deliveries from its own row, o.ConnectFrom<<YourRoot>, <YourKey>>([r => r.<YourKeyA>, r => r.<YourKeyB>], k => k.<YourSecret>) on a table held by "
        + "migrationBuilder.EnableScopeHolderIsolation, whose rows Levee binds to their holder; a Connect from settings makes a caller that holds none.");

    public static readonly RunTimeCheck HandedFromTenant = new(Area,
        "A vendor's delivery bound to a tenant's scope, a partition or a parent was handed to {0}: only a delivery bound to the platform is handed a partition, since any other's binding already holds where it writes. "
        + "Fix: send its operations where its binding holds them, each naming its scope in its input; hand a delivery off only from a connection bound to the platform.");

    public static readonly RunTimeCheck HandedMidSend = new(Area,
        "A vendor's delivery's hook handed it to a partition while it sent {0}: what a send opens (a stream) would go on where it was opened, on either side of the handoff. "
        + "Fix: await each send and the handoff in turn: await send.HandToAsync(<yourPartition>, ct), then the sends that write there.");

    public static readonly RunTimeCheck ReadWrites = new(Area,
        "{0} was sent as a delivery's read, but it writes: a write sent so would run again on every attempt. Fix: send it with WriteAsync(step, ...), as a named step.");

    public static readonly RunTimeCheck WriteIsRead = new(Area,
        "Step {0} sends {1} as a write, but it only reads. Fix: ReadAsync for a read, or DecideAsync(step, ...) for one whose answer decides what follows.");

    public static readonly RunTimeCheck DecisionUnreadable = new(Area,
        "Step {0}'s decision {1} isn't one a delivery can record and read back: {2}. Fix: decide on a record of the contract language.");

    public static readonly RunTimeCheck SentAsAnother = new(Area,
        "{0}, run for a vendor's delivery, sent {1} as a {2}, not as the delivery's caller: it would run outside the delivery's binding and attempt, and again if the delivery does. "
        + "Fix: send it as the delivery's caller, from the hook with InboundSender.WriteAsync(step, ...) or ReadAsync(...), from a poll with InboundPoll.ReadAsync(...), "
        + "from a handler, a stream, or a job or process the delivery enqueued or started with its context.Principal; or keep the write in its handler's own transaction.");

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "A vendor's deliveries were {0} outside an operation's handler (an access policy, an admission, a task left running), where no transaction or scope holds what's reached. "
        + "Fix: take IInboundDeliveries in the handler of the operation that reads or replays them.");

    public static readonly RunTimeCheck ReplayFromRead = new(Area,
        "{0} replays a vendor's delivery, but declares only reads: a replay queues the delivery's processing again. "
        + "Fix: declare the operation a write (Effects = Effects.Write, Idempotency = Idempotency.Idempotent), and replay from its handler.");

    public static readonly StartupCheck UnsealedAtStart = new(Area,
        "The inbound sources {0} keep what they accept sealed, and Levee's jobs here have no args protector: nothing would seal a delivery or what its processing keeps, so the app doesn't start. "
        + "Fix: reference the Oxbow.DataProtection package where the app composes, at the version of Oxbow Levee.Oxbow takes, and call AddLeveeOxbow(...).AddLeveeJobs().AddArgsEncryption(...), "
        + "over a key ring every node shares, in every Host that accepts or processes deliveries.");
}

/// <summary>
/// A delivery's binding as a job or a process it enqueued or started keeps it, so the run is held where the delivery was:
/// never handed, since a delivery handed to a partition enqueues nothing. Its holder is left out where there's none, so an unheld
/// delivery's job args, and their unique key, are as they were.
/// </summary>
internal sealed record DeliveryBound(string Namespace, string? Scope, string? Parent, string? Partition, string? HandedTo,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Holder = null)
{
    public static DeliveryBound? Of(Principal principal) => Dispatcher.DeliveryBinding(principal) is { } binding
        ? new(binding.Namespace, binding.Scope, binding.Parent, binding.Partition, binding.HandedTo, binding.Holder)
        : null;

    public void Hold(Principal principal) =>
        Dispatcher.BindToDelivery(principal, InboundBinding.Kept(Namespace, Scope, Parent, Partition, Holder) with { HandedTo = HandedTo });
}

public sealed partial class Dispatcher
{
    // A delivery's caller, held to the binding its delivery was accepted under, by whatever path it reaches the dispatcher.
    private static readonly ConditionalWeakTable<Principal, InboundBinding> Bound = [];

    /// <summary>
    /// Holds every operation <paramref name="principal"/> sends, reads included, to <paramref name="binding"/>: its scope, a
    /// scope of its partition, a partition of its parent (the unit of work pins which), or, bound to the platform, no tenant's scope (a <c>Platform</c>
    /// or <c>Unscoped</c> operation) or, once handed, a scope of the partition it was handed to, before its handler reads anything.
    /// </summary>
    internal static void BindToDelivery(Principal principal, InboundBinding binding) => Bound.AddOrUpdate(principal, binding);

    /// <summary>The binding <paramref name="principal"/>'s delivery holds it to; null when it sends for none.</summary>
    internal static InboundBinding? DeliveryBinding(Principal principal) => Bound.TryGetValue(principal, out var binding) ? binding : null;

    /// <summary>
    /// What a delivery handed to a partition may not enqueue: a handoff is its attempt's alone, and a job runs later, outside
    /// that attempt.
    /// </summary>
    internal static Error? HandedOff(string operation, Principal principal) =>
        IsHanded(principal)
            ? Error.Forbidden(LeveeErrors.ScopeViolation, $"{operation} is enqueued by a vendor's delivery handed to a partition, which nothing holds there as the job runs.")
            : null;

    /// <summary>Whether <paramref name="principal"/> sends for a platform's delivery its hook handed to a partition.</summary>
    internal static bool IsHanded(Principal principal) => Bound.TryGetValue(principal, out var binding) && binding.Handed;

    /// <summary>
    /// A delivery's hook, its handlers and the streams they open send only as the delivery's caller: one sent as anyone else
    /// (a record a Composition class sends as the system) would run with none of the delivery's holds (its binding, its
    /// attempt, its step's key). A bug, thrown before its handler runs.
    /// </summary>
    private static void HoldToDelivery(OperationDescriptor descriptor, Observation observed, Principal principal)
    {
        if (observed.Caller is ({ } caller, var name) && Bound.TryGetValue(caller, out _) && !ReferenceEquals(caller, principal))
        {
            throw new InvalidOperationException(InboundChecks.SentAsAnother.Format(name, descriptor.Name, principal.GetType().Name));
        }
    }

    private static Result<WorkScope> HoldToBinding(Result<WorkScope> scoped, OperationDescriptor descriptor, Principal principal)
    {
        if (!scoped.IsSuccess || !Bound.TryGetValue(principal, out var binding))
        {
            return scoped;
        }
        var scope = scoped.Value;
        var fits = binding.AtPlatform
            ? binding.Handed
                ? scope.Partition == binding.HandedTo && !scope.Unscoped && scope.Parent is null
                // Handed on an earlier attempt: it reads at the platform's level to route again, and writes only once handed.
                : (scope.Platform || scope.Unscoped) && (descriptor.ReadOnly || binding.HandedTo is null)
            : binding.Scope is { } key
                ? scope.Key == key && !scope.Unscoped && scope.Parent is null
                  && (binding.Holder is null || (scope.Holder == binding.Holder && !scope.EveryHolder))
                : binding.Partition is { } partition
                ? scope.Partition == partition && !scope.Unscoped && scope.Parent is null
                : principal is IParentScopedPrincipal held && held.ParentKey == binding.Parent
                  && !scope.Unscoped && (scope.Parent == binding.Parent || (scope.Parent is null && scope.Key is not null));
        return fits
            ? scoped
            : Error.Forbidden(LeveeErrors.ScopeViolation,
                $"{descriptor.Name} would run {(scope.Key is { } where ? $"in {where}" : scope.Parent is { } parent ? $"at {parent}'s level" : scope.Unscoped ? "in no one's scope" : "across every scope")}"
                + $"{(scope.Holder is { } holder ? $" holding {holder}" : scope.EveryHolder ? " reaching every holder" : "")}, "
                + (binding.HandedTo is not null ? "outside the partition its vendor's delivery was handed to." : "outside where its vendor's delivery was accepted."));
    }
}
