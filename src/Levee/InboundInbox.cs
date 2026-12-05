using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>A source as registered: its name, its type, its options, and how its record is read and its hook called.</summary>
internal sealed class InboundSource(string name, Type type, Type record, InboundOptions options,
    Func<IServiceProvider, InboundEnvelope, InboundMaterial, DateTimeOffset, bool> verify,
    Func<IServiceProvider, InboundEnvelope, string?> eventId,
    Func<IServiceProvider, ReadOnlyMemory<byte>, InboundDelivery, InboundSender, CancellationToken, Task<Result<Unit>>?> deliver)
{
    public string Name { get; } = name;

    public Type Type { get; } = type;

    public Type Record { get; } = record;

    public InboundOptions Options { get; } = options;

    public bool Verify(IServiceProvider services, InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => verify(services, envelope, material, now);

    public string? EventId(IServiceProvider services, InboundEnvelope envelope) => eventId(services, envelope);

    /// <summary>The hook, its record read from <paramref name="body"/>; null when the body doesn't read as the record.</summary>
    public Task<Result<Unit>>? Deliver(IServiceProvider services, ReadOnlyMemory<byte> body, InboundDelivery delivery, InboundSender send, CancellationToken ct) =>
        deliver(services, body, delivery, send, ct);

    public static InboundSource Of<TSource, TRecord>(string name, InboundOptions options)
        where TSource : class, IInboundSource<TRecord>
        where TRecord : class
    {
        var json = new System.Text.Json.JsonSerializerOptions(LeveeJson.Answers)
        {
            PropertyNamingPolicy = Naming(options.Naming),
        };
        return new(name, typeof(TSource), typeof(TRecord), options,
            (services, envelope, material, now) => services.GetRequiredService<TSource>().Verify(envelope, material, now),
            (services, envelope) => services.GetRequiredService<TSource>().EventId(envelope),
            (services, body, delivery, send, ct) =>
            {
                TRecord? record;
                try
                {
                    record = System.Text.Json.JsonSerializer.Deserialize<TRecord>(body.Span, json);
                }
                catch (System.Text.Json.JsonException)
                {
                    return null;
                }
                return record is null ? null : services.GetRequiredService<TSource>().DeliverAsync(record, delivery, send, ct);
            });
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

/// <summary>
/// Where a delivery's processing is queued and how what it keeps is sealed: Levee's jobs', which seal with the key ring every
/// node shares. Null <see cref="Seal"/> where jobs don't seal, which a Host with a source refuses as it starts.
/// </summary>
internal interface IInboundQueue
{
    /// <summary>The job table, schema-qualified, the owner named for Levee's functions.</summary>
    string Table { get; }

    ResultSeal? Seal { get; }
}

/// <summary>A delivery as the inbox keeps it.</summary>
internal sealed record InboundReceipt(Guid Id, string Source, string Namespace, string KeyKind, string EventKey, string Connection, string Subject,
    string? Scope, string? Parent, string? Payload, string State, int Attempts, int MaxAttempts, DateTimeOffset ReceivedAt)
{
    // A platform's delivery binds only the system: a same-named caller of another kind isn't who it was accepted as.
    public bool Binds(Principal caller, InboundBinding binding) =>
        caller.Subject == Subject && binding.Namespace == Namespace && binding.Scope == Scope && binding.Parent == Parent
        && (!binding.AtPlatform || caller is SystemPrincipal);
}

/// <summary>
/// Levee's inbox (<c>levee_inbound</c>), reached only through its functions, in the unit of work open in the current DI scope:
/// one of Levee's own, marked so first (<see cref="OwnAsync"/>), or a delivery's write (its hold).
/// </summary>
internal interface IInbox
{
    /// <summary>Marks this transaction Levee's own bookkeeping of deliveries: never in a unit that runs a handler.</summary>
    Task OwnAsync(CancellationToken ct);

    /// <summary>Keeps the delivery and makes its job; a duplicate keeps nothing new and names the delivery it repeats.</summary>
    Task<(Guid Id, bool Duplicate)> AcceptAsync(string jobs, Guid id, string source, InboundBinding binding, string keyKind, string key, string connection,
        string subject, string payload, string queue, int maxAttempts, CancellationToken ct);

    /// <summary>Holds a delivery's write to its job's attempt and the binding it was accepted under, or throws <see cref="AttemptSuperseded"/>.</summary>
    Task HoldAsync(Guid receipt, JobLink job, DateTimeOffset attempted, CancellationToken ct);

    /// <summary>The delivery <paramref name="job"/> processes, its attempt counted once; null when it names none.</summary>
    Task<InboundReceipt?> LoadAsync(JobLink job, DateTimeOffset attempted, CancellationToken ct);

    Task<string> DecideAsync(Guid receipt, string step, string result, CancellationToken ct);

    Task<string?> DecisionAsync(Guid receipt, string step, CancellationToken ct);

    /// <summary>How the delivery ended, by the attempt still running, or throws <see cref="AttemptSuperseded"/>.</summary>
    Task SettleAsync(JobLink job, DateTimeOffset attempted, string state, string? code, string? reason, CancellationToken ct);

    /// <summary>The pending deliveries of <paramref name="source"/> whose job is gone or final: what no run of it will process.</summary>
    Task<IReadOnlyList<Guid>> StrandedAsync(string jobs, string source, CancellationToken ct);

    Task<string> RequeueAsync(Guid receipt, string jobs, string queue, CancellationToken ct);

    Task SweepAsync(string source, TimeSpan retain, TimeSpan replay, CancellationToken ct);
}

/// <summary>What the vendor is answered.</summary>
internal enum InboundAnswer
{
    Accepted,
    Duplicate,
    Unknown,
    Unverified,
    Unavailable,
}

/// <summary>
/// A delivery taken from the vendor: its connection read once, its signature verified with that connection's material, its
/// event named from what the signature covers, then kept, sealed, with its processing job, in a transaction of Levee's own.
/// </summary>
internal sealed partial class InboundAcceptor(IServiceScopeFactory scopes, Dispatcher dispatcher, IEnumerable<InboundSource> sources, TimeProvider time,
    IServiceProvider root, ILogger<InboundAcceptor> log)
{
    private static readonly SystemPrincipal Inbox = new("levee.inbound");

    private readonly Dictionary<Type, InboundSource> _sources = sources.ToDictionary(s => s.Type);

    public InboundSource Find(Type source) =>
        _sources.TryGetValue(source, out var found) ? found : throw new InvalidOperationException(InboundChecks.NotRegistered.Format(source.Name));

    public async Task<InboundAnswer> AcceptAsync(InboundSource source, string connection, InboundEnvelope envelope, CancellationToken ct)
    {
        var answer = await AnswerAsync(source, connection, envelope, ct);
        Telemetry.Delivery(source.Name, answer.ToString().ToLowerInvariant(), log);
        return answer;
    }

    private async Task<InboundAnswer> AnswerAsync(InboundSource source, string connection, InboundEnvelope envelope, CancellationToken ct)
    {
        var queue = root.GetService<IInboundQueue>() is { Seal: { } seal } held ? (held.Table, seal) : throw new InvalidOperationException(InboundChecks.Unsealed.Format(source.Name));
        await using var services = OwnedScope.Of(scopes, log, source.Name);
        InboundConnection? found;
        try
        {
            found = await source.Options.Connect!(services.ServiceProvider, connection, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogConnectFailed(log, e, source.Name);
            return InboundAnswer.Unavailable;
        }
        if (found is null)
        {
            return InboundAnswer.Unknown;
        }
        Fits(source, found);
        if (!source.Verify(services.ServiceProvider, envelope, found.Material, time.GetUtcNow()))
        {
            return InboundAnswer.Unverified;
        }
        var id = source.EventId(services.ServiceProvider, envelope);
        var (kind, key) = id is not null && !source.Options.IdentifyByBody
            ? ("vendor", id)
            : ("body_hash", Convert.ToHexStringLower(SHA256.HashData(envelope.Body.Span)));
        var payload = queue.seal.Seal(Convert.ToBase64String(envelope.Body.Span));
        try
        {
            var (_, duplicate) = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a vendor's delivery", async (unit, token) =>
            {
                var inbox = unit.GetRequiredService<IInbox>();
                await inbox.OwnAsync(token);
                return await inbox.AcceptAsync(queue.Table, Guid.CreateVersion7(), source.Name, found.Binding, kind, key, connection, found.Caller.Subject, payload,
                    source.Options.Queue, source.Options.MaxAttempts, token);
            }, ct);
            return duplicate ? InboundAnswer.Duplicate : InboundAnswer.Accepted;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogAcceptFailed(log, e, source.Name);
            return InboundAnswer.Unavailable;
        }
    }

    /// <summary>A binding its principal can't run under: the app's bug, thrown before anything is kept.</summary>
    internal static void Fits(InboundSource source, InboundConnection connection)
    {
        if (connection.Binding.Parent is { } parent && (connection.Caller is not IParentScopedPrincipal held || held.ParentKey != parent))
        {
            throw new InvalidOperationException(InboundChecks.ParentUnheld.Format(source.Name, connection.Caller.GetType().Name, parent));
        }
        if (connection.Binding.AtPlatform && connection.Caller is not SystemPrincipal)
        {
            throw new InvalidOperationException(InboundChecks.PlatformNotSystem.Format(source.Name, connection.Caller.GetType().Name));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s connection couldn't be read; the vendor is answered 503")]
    private static partial void LogConnectFailed(ILogger logger, Exception exception, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s delivery couldn't be kept; the vendor is answered 503")]
    private static partial void LogAcceptFailed(ILogger logger, Exception exception, string source);
}

/// <summary>A Host with a source needs Levee's jobs, sealing, to keep and process what it accepts.</summary>
internal sealed class InboundAtStart : IStartCheck
{
    public static readonly InboundAtStart Instance = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var names = services.GetServices<InboundSource>().Select(s => s.Name).ToList();
        IReadOnlyList<string> problems = names.Count == 0 || services.GetService<IInboundQueue>() is { Seal: not null }
            ? []
            : [InboundChecks.UnsealedAtStart.Format(string.Join(", ", names))];
        return Task.FromResult(problems);
    }
}

internal static class InboundChecks
{
    private const string Area = "Inbound";

    public static readonly RunTimeCheck NoConnect = new(Area,
        "The inbound source {0} has no Connect: nothing reads the connection a delivery names. "
        + "Fix: o.Connect = (services, connection, ct) => ..., reading the connection where the app keeps it and making its InboundConnection.");

    public static readonly RunTimeCheck OutOfBounds = new(Area,
        "The inbound source {0}'s options are out of bounds: MaxAttempts and MaxBytes are 1 or more, Retain and ReplayFor longer than zero, and Queue named. "
        + "Fix: set each within them, or leave it at its default.");

    public static readonly RunTimeCheck Twice = new(Area,
        "The inbound source {0} ({1}) is registered twice, by name or by type: a delivery would be kept under one and processed by the other. "
        + "Fix: register each source once, under a name of its own.");

    public static readonly RunTimeCheck NotRegistered = new(Area,
        "{0} is mapped as a webhook but isn't registered. Fix: AddLeveeInbound<{0}, TRecord>(name, o => o.Connect = ...) where the app composes.");

    public static readonly RunTimeCheck Unsealed = new(Area,
        "The inbound source {0} has nothing to seal a delivery with: Levee's jobs aren't composed here, or have no args protector. "
        + "Fix: AddLeveeOxbow(...).AddLeveeJobs().AddArgsEncryption(...), over a key ring every node shares, in every Host that accepts or processes deliveries.");

    public static readonly RunTimeCheck ParentUnheld = new(Area,
        "The inbound source {0}'s connection is bound under the parent {2}, but its caller, a {1}, isn't held to that parent: its writes would run where nothing holds them. "
        + "Fix: make the connection's caller an IParentScopedPrincipal whose ParentKey is the binding's parent.");

    public static readonly RunTimeCheck PlatformNotSystem = new(Area,
        "The inbound source {0}'s connection is bound to the platform, but its caller, a {1}, isn't the system: a vendor account the platform holds acts for no tenant or member. "
        + "Fix: make the connection's caller a SystemPrincipal named for the vendor's account (new SystemPrincipal(\"<vendor account>\")), where the app composes.");

    public static readonly RunTimeCheck ReadWrites = new(Area,
        "{0} was sent as a delivery's read, but it writes: a write sent so would run again on every attempt. Fix: send it with WriteAsync(step, ...), as a named step.");

    public static readonly RunTimeCheck WriteIsRead = new(Area,
        "Step {0} sends {1} as a write, but it only reads. Fix: ReadAsync for a read, or DecideAsync(step, ...) for one whose answer decides what follows.");

    public static readonly RunTimeCheck DecisionUnreadable = new(Area,
        "Step {0}'s decision {1} isn't one a delivery can record and read back: {2}. Fix: decide on a record of the contract language.");

    public static readonly RunTimeCheck SentAsAnother = new(Area,
        "{0}, sent by a vendor's delivery, sent {1} as a {2}, not as the delivery's caller: it would commit outside the delivery's binding and attempt, and run again if the delivery does. "
        + "Fix: send it from the delivery's hook with InboundSender.WriteAsync(step, ...), as the connection, or keep it in {0}'s own transaction.");

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "A vendor's deliveries were {0} outside an operation's handler (an access policy, an admission, a task left running), where no transaction or scope holds what's reached. "
        + "Fix: take IInboundDeliveries in the handler of the operation that reads or replays them.");

    public static readonly RunTimeCheck ReplayFromRead = new(Area,
        "{0} replays a vendor's delivery, but declares only reads: a replay queues the delivery's processing again. "
        + "Fix: declare the operation a write (Effects = Effects.Write, Idempotency = Idempotency.Idempotent), and replay from its handler.");

    public static readonly StartupCheck UnsealedAtStart = new(Area,
        "The inbound sources {0} keep what they accept sealed, and Levee's jobs here have no args protector: nothing would seal a delivery or what its processing keeps, so the app doesn't start. "
        + "Fix: AddLeveeOxbow(...).AddLeveeJobs().AddArgsEncryption(...), over a key ring every node shares, in every Host that accepts or processes deliveries.");
}

public sealed partial class Dispatcher
{
    // A delivery's caller, held to the binding its delivery was accepted under, by whatever path it reaches the dispatcher.
    private static readonly ConditionalWeakTable<Principal, InboundBinding> Bound = [];

    /// <summary>
    /// Holds every operation <paramref name="principal"/> sends, reads included, to <paramref name="binding"/>: its scope, a
    /// partition of its parent (the unit of work pins which), or, bound to the platform, no tenant's scope (a <c>Platform</c>
    /// or <c>Unscoped</c> operation), before its handler reads anything.
    /// </summary>
    internal static void BindToDelivery(Principal principal, InboundBinding binding) => Bound.AddOrUpdate(principal, binding);

    /// <summary>
    /// A delivery's handler sends only as the delivery's caller: one sent as anyone else (a record a Composition class sends
    /// as the system) would commit with none of the delivery's holds (its binding, its attempt, its step's key). A bug,
    /// thrown before its handler runs.
    /// </summary>
    private static void HoldToDelivery(OperationDescriptor descriptor, Observation observed, Principal principal)
    {
        if (observed.SentBy is { } sender && Bound.TryGetValue(sender.Principal, out _) && !ReferenceEquals(sender.Principal, principal))
        {
            throw new InvalidOperationException(InboundChecks.SentAsAnother.Format(sender.Descriptor.Name, descriptor.Name, principal.GetType().Name));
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
            ? scope.Platform || scope.Unscoped
            : binding.Scope is { } key
                ? scope.Key == key && !scope.Unscoped && scope.Parent is null
                : principal is IParentScopedPrincipal held && held.ParentKey == binding.Parent
                  && !scope.Unscoped && (scope.Parent == binding.Parent || (scope.Parent is null && scope.Key is not null));
        return fits
            ? scoped
            : Error.Forbidden(LeveeErrors.ScopeViolation,
                $"{descriptor.Name} would run {(scope.Key is { } where ? $"in {where}" : scope.Parent is { } parent ? $"at {parent}'s level" : scope.Unscoped ? "in no one's scope" : "across every scope")}, "
                + "outside where its vendor's delivery was accepted.");
    }
}
