using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>What a call sent from inside another is refused for, before the sent operation's handler runs.</summary>
internal static class SendChecks
{
    private const string Area = "Operations & the pipeline";

    public static readonly RunTimeCheck SentAfterItEnded = new(Area,
        "{0} was sent from {1}: it acts for no call, so nothing holds what it sends to anyone's contract. Fix: send it "
        + "from the handler, awaited before the handler returns; work that runs after an operation is a job it enqueues (IJobs).");

    public static readonly RunTimeCheck CheckSendsEffects = new(Area,
        "{0}, which declares {1}, was sent from {2}: a check has no effects, and the call it checks is retried as "
        + "what that call declares. Fix: send {0} from the handler of an operation that declares {1}.");

    public static readonly RunTimeCheck SendsBeyondItsEffects = new(Area,
        "{0} sends {1}, which declares {2}, and {0} doesn't: what an operation sends is what it does, and "
        + "{0}'s callers retry it as what it declares. Fix: declare {2} on {0}, or send {1} from an operation that does.");

    public static readonly RunTimeCheck ProcessSendsUnrepeatable = new(Area,
        "{0} sent {1}, which declares that repeating it isn't safe ({2}): a process runs at least once, from "
        + "the top after a failure or a snooze, so it would send {1} again, and what it did committed on its own. Fix: declare "
        + "{1} Idempotent (a repeat leaves the same state) or Conflicts (a repeat is refused), as a job's operation is.");

    public static readonly RunTimeCheck SendsLessRepeatable = new(Area,
        "{0} may be run again and {1}, which it sends, may not ({2}): a repeat of {0} would send "
        + "{1} again, and what it did committed on its own. Fix: declare {0} no safer to repeat than {1}, or make "
        + "{1} as safe to repeat as {0}.");

    public static readonly RunTimeCheck StreamUnderSharedFill = new(Area,
        "{0} was {1} under {2}, a read kept AcrossScopes: a stream runs as a call of its own, past what holds the fill to the provider's "
        + "own credential or the platform's and away from the reads each scope keeps, and what it streams would be kept for every tenant. Fix: send {2} "
        + "the reads it needs, held as it is, dispatcher.SendAsync(new <YourRead>(<YourArguments>), context.Principal, ct); or take "
        + "AcrossScopes off {2}.");
}

/// <summary>
/// What sent a call from inside another: an operation's handler, a call's check (its access policy, an admission, an
/// authorization asked alone), a process's run, or a task one of them left running after it ended. What an operation does is
/// what it declares, with everything it sends: an effect of what it sends is its own, and a repeat of it (a client's, a
/// job's, a process's next run) sends again what it sent, which committed on its own. A check has no effects, so what it
/// sends is held as a read's is; a process runs at least once, so it sends only what may run again; and what's left running
/// after its handler or check ended acts for no call, so it sends nothing.
/// </summary>
internal sealed record Sender(string Name, Effects Effects, bool MayRunAgain, Sender.Kind By)
{
    internal enum Kind
    {
        Handler,
        Check,
        Process,
        Ended,
    }

    public static Sender Check { get; } = new("a check (an access policy, a module's grant, an admission or a flag source)", Effects.Read, MayRunAgain: true, Kind.Check);

    public static Sender Process { get; } = new("a process's run", Effects.Read | Effects.Write | Effects.External, MayRunAgain: true, Kind.Process);

    public static Sender Ended { get; } = new("a task left running after the handler or check that started it ended", Effects.None, MayRunAgain: true,
        Kind.Ended);

    public static Sender Of(OperationDescriptor operation) => new(operation.Name, operation.Effects, operation.MayRunAgain, Kind.Handler);

    /// <summary>Why <paramref name="sent"/> would do what its sender doesn't declare; null when it wouldn't.</summary>
    public string? Exceeds(OperationDescriptor sent)
    {
        if (By == Kind.Ended)
        {
            return SendChecks.SentAfterItEnded.Format(sent.Name, Name);
        }
        var beyond = sent.Effects & ~Effects & ~Effects.Read;
        if (beyond != Effects.None)
        {
            return By == Kind.Check
                ? SendChecks.CheckSendsEffects.Format(sent.Name, beyond, Name)
                : SendChecks.SendsBeyondItsEffects.Format(Name, sent.Name, beyond);
        }
        return MayRunAgain && !sent.MayRunAgain
            ? By == Kind.Process
                ? SendChecks.ProcessSendsUnrepeatable.Format(Name, sent.Name, sent.Idempotency)
                : SendChecks.SendsLessRepeatable.Format(Name, sent.Name, sent.Idempotency)
            : null;
    }
}

/// <summary>One operation's contract: what the pipeline enforces and every projection shows. Built by the generator.</summary>
public abstract class OperationDescriptor
{
    private protected OperationDescriptor(string name, string summary, string access, Effects effects, Idempotency idempotency,
        bool platform, bool @internal, IReadOnlyList<Attribute> metadata, IReadOnlyList<string> errors, Type inputType, Type resultType,
        bool callerScoped = false, bool unscoped = false, bool resultNullable = false, ScopeLevel level = ScopeLevel.Partition, Join joins = Join.None)
    {
        Joins = joins;
        ResultNullable = resultNullable || Nullable.GetUnderlyingType(resultType) is not null;
        Level = level;
        CallerScoped = callerScoped;
        Unscoped = unscoped;
        Errors = errors;
        Platform = platform;
        Internal = @internal;
        Metadata = metadata;
        Name = name;
        Summary = summary;
        Access = access;
        Effects = effects;
        Idempotency = idempotency;
        InputType = inputType;
        ResultType = resultType;
    }

    public string Name { get; }
    public string Summary { get; }
    public string Access { get; }
    public Effects Effects { get; }
    public Idempotency Idempotency { get; }

    /// <summary>Acts across every scope, as its contract declares.</summary>
    public bool Platform { get; }

    /// <summary>Runs in its caller's scope, the principal's, not its input's.</summary>
    public bool CallerScoped { get; }

    /// <summary>Runs in no one's scope: no tenant's rows, only what every scope shares.</summary>
    public bool Unscoped { get; }

    /// <summary>The level its scope is at: <see cref="ScopeLevel.Parent"/> runs at its caller's parent's.</summary>
    public ScopeLevel Level { get; }

    /// <summary>How a person who isn't yet a member joins its partition as its unit of work opens; <see cref="Join.None"/> for most.</summary>
    public Join Joins { get; }

    /// <summary>Whose held rows it reaches, as its contract declares (<see cref="OperationAttribute.Holders"/>).</summary>
    public Holders Holders { get; private set; }

    /// <summary>
    /// It declares <see cref="Holders.Any"/>, as the generator read it from the contract. Generated, never written by hand (LEVEE020).
    /// </summary>
    /// <returns>This descriptor.</returns>
    public OperationDescriptor ReachingEveryHolder()
    {
        Holders = Holders.Any;
        return this;
    }

    /// <summary>
    /// It declares <see cref="Holders.Consent"/>, as the generator read it from the contract. Generated, never written by hand (LEVEE020).
    /// </summary>
    /// <returns>This descriptor.</returns>
    public OperationDescriptor ConsentingForHolder()
    {
        Holders = Holders.Consent;
        return this;
    }

    /// <summary>The platform's own: never projected to a client.</summary>
    public bool Internal { get; }

    /// <summary>
    /// The module of Levee's own that contributes it (<see cref="LeveeModuleOperationAttribute"/>), or null for the app's own: what
    /// makes it the platform's staff's alone (<see cref="StaffOnly"/>).
    /// </summary>
    public string? Module { get; private set; }

    /// <summary>
    /// It's the module's, as the generator read it from the contract. Generated, never written by hand (LEVEE020).
    /// </summary>
    /// <returns>This descriptor.</returns>
    public OperationDescriptor OfModule(string module)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        Module = module;
        return this;
    }

    /// <summary>A module's operation is the platform's staff's alone, unless the app opens it (<c>o.BeyondStaff&lt;TOperation&gt;()</c>).</summary>
    public bool StaffOnly => Module is not null;

    /// <summary>A call from outside runs only once a person approved it (<see cref="OperationAttribute.Destructive"/>).</summary>
    public bool Destructive { get; private set; }

    /// <summary>
    /// It declares <see cref="OperationAttribute.Destructive"/>, as the generator read it from the contract. Generated, never
    /// written by hand (LEVEE020).
    /// </summary>
    /// <returns>This descriptor.</returns>
    public OperationDescriptor DestructiveCall()
    {
        Destructive = true;
        return this;
    }

    /// <summary>Its write ends its partition (<see cref="OperationAttribute.EndsPartition"/>): <see cref="IMemberships.EndAsync"/> is called from it alone.</summary>
    public bool EndsPartition { get; private set; }

    /// <summary>
    /// It declares <see cref="OperationAttribute.EndsPartition"/>, as the generator read it from the contract. Generated, never
    /// written by hand (LEVEE020).
    /// </summary>
    /// <returns>This descriptor.</returns>
    public OperationDescriptor EndingPartition()
    {
        EndsPartition = true;
        return this;
    }

    /// <summary>A subscription: it answers with a stream (<see cref="ISubscription{TItem}"/>), not once.</summary>
    public bool Streams { get; private protected init; }

    /// <summary>The app's <see cref="OperationMetadataAttribute"/> attributes on the operation.</summary>
    public IReadOnlyList<Attribute> Metadata { get; }

    /// <summary>The codes its handler fails with, as declared; Levee's own (<see cref="LeveeErrors"/>) come on top.</summary>
    public IReadOnlyList<string> Errors { get; }

    public bool Declares(string code) => LeveeErrors.All.Contains(code) || Errors.Contains(code, StringComparer.Ordinal);

    public TMetadata? Get<TMetadata>()
        where TMetadata : Attribute =>
        Metadata.OfType<TMetadata>().FirstOrDefault();

    public Type InputType { get; }
    public Type ResultType { get; }

    /// <summary>Whether its result (a subscription's item) may be null, as its contract declares it: a type alone loses that for a reference.</summary>
    public bool ResultNullable { get; }

    /// <summary>
    /// Where its result takes null at every depth, as its contract declares it (<see cref="HoldingResult"/>); without the
    /// generator's word, what the type alone says.
    /// </summary>
    internal ContractNulls ResultNulls => _resultNulls ??= ContractNulls.Of(ResultType, ResultNullable);

    private ContractNulls? _resultNulls;

    /// <summary>
    /// Where its result takes null below its own place, as the generator read it from the contract
    /// (<c>!&lt;?&gt;</c>: a list whose items take null), which no type holds at run time. Generated, never written by hand
    /// (LEVEE020).
    /// </summary>
    /// <returns>This descriptor.</returns>
    public OperationDescriptor HoldingResult(string nulls)
    {
        ArgumentNullException.ThrowIfNull(nulls);
        _resultNulls = ContractNulls.Parse(nulls) with { TakesNull = ResultNullable };
        return this;
    }

    /// <summary>Runs in a read-only transaction: a write fails at the database.</summary>
    public bool ReadOnly => Declared.ReadOnly(Effects);

    public bool Audited => !ReadOnly;

    /// <summary>
    /// Whether a failed try may be tried again, by what it declares, for every runner that retries (a client, a job, a
    /// process's next run): a read freely; a write only where a repeat of what it wrote in the platform is held
    /// (<paramref name="writesHeld"/>: the client's idempotency key, or <see cref="MayRunAgain"/>'s declaration). What an
    /// operation does outside the platform is held by its declaration too: it's <see cref="Idempotency.Idempotent"/>
    /// (LEVEE105).
    /// </summary>
    internal bool MayTryAgain(bool writesHeld) => ReadOnly || writesHeld;

    /// <summary><see cref="MayTryAgain"/> for work that runs at least once (a job, a process's run), held by what it declares alone.</summary>
    internal bool MayRunAgain => Declared.MayRunAgain(Effects, Idempotency);

    public static OperationDescriptor Create<TOperation, TResult>(string name, string summary, string access, Effects effects,
        Idempotency idempotency, bool platform, bool @internal = false, IReadOnlyList<Attribute>? metadata = null, IReadOnlyList<string>? errors = null,
        bool callerScoped = false, bool unscoped = false, bool resultNullable = false, ScopeLevel level = ScopeLevel.Partition)
        where TOperation : class, IOperation<TResult> =>
        new OperationDescriptor<TOperation, TResult>(name, summary, access, effects, idempotency, platform, @internal, metadata ?? [], errors ?? [], callerScoped,
            unscoped, resultNullable, level, Join.None);

    /// <summary>A descriptor whose operation joins its caller to its partition, or its parent: what the generator makes for <c>Joins</c>.</summary>
    public static OperationDescriptor CreateJoining<TOperation, TResult>(string name, string summary, string access, Effects effects,
        Idempotency idempotency, Join joins, bool @internal = false, IReadOnlyList<Attribute>? metadata = null, IReadOnlyList<string>? errors = null,
        bool resultNullable = false, ScopeLevel level = ScopeLevel.Partition)
        where TOperation : class, IOperation<TResult> =>
        new OperationDescriptor<TOperation, TResult>(name, summary, access, effects, idempotency, platform: false, @internal, metadata ?? [], errors ?? [], false,
            false, resultNullable, level, joins);

    /// <summary>A subscription's descriptor. Its result type is the type of each item.</summary>
    public static OperationDescriptor CreateSubscription<TSubscription, TItem>(string name, string summary, string access, bool platform,
        bool @internal = false, IReadOnlyList<Attribute>? metadata = null, bool callerScoped = false, bool unscoped = false, bool resultNullable = false)
        where TSubscription : class, ISubscription<TItem> =>
        new SubscriptionDescriptor<TSubscription, TItem>(name, summary, access, platform, @internal, metadata ?? [], callerScoped, unscoped, resultNullable);

    /// <summary>The handler, resolved with its dependencies from the call's scope: resolving can fail before any of it runs.</summary>
    internal virtual HandleOperation HandlerOf(IServiceProvider services) => throw new InvalidOperationException($"{Name} streams: subscribe to it.");

    /// <summary>The handler <see cref="HandlerOf"/> resolves, by its type: what a kept result's build is told by.</summary>
    internal virtual Type HandlerType(IServiceProvider services) => throw new InvalidOperationException($"{Name} streams: subscribe to it.");

    /// <summary>What it's counted against (<see cref="QuotaAttribute"/>), or null where it isn't.</summary>
    internal QuotaAttribute? Quota => Get<QuotaAttribute>();

    /// <summary>How its result is kept (<see cref="CachedAttribute"/>), or null where it isn't.</summary>
    internal CachedAttribute? Cached => Get<CachedAttribute>();

    internal virtual IAsyncEnumerable<object?> SubscribeAsync(IServiceProvider services, IOperation operation, SubscriptionContext context,
        CancellationToken ct) =>
        throw new InvalidOperationException($"{Name} answers once: send it.");

    /// <summary>The handler a subscription resumes with where one's registered (<see cref="IResumableSubscriptionHandler{TSubscription, TItem}"/>); null for anything else.</summary>
    internal virtual Type? ResumableHandler => null;
}

internal sealed class SubscriptionDescriptor<TSubscription, TItem> : OperationDescriptor
    where TSubscription : class, ISubscription<TItem>
{
    public SubscriptionDescriptor(string name, string summary, string access, bool platform, bool @internal, IReadOnlyList<Attribute> metadata,
        bool callerScoped, bool unscoped, bool resultNullable)
        : base(name, summary, access, Effects.Read, Idempotency.Safe, platform, @internal, metadata, [], typeof(TSubscription), typeof(TItem), callerScoped,
            unscoped, resultNullable) =>
        Streams = true;

    internal override Type ResumableHandler => typeof(IResumableSubscriptionHandler<TSubscription, TItem>);

    internal override async IAsyncEnumerable<object?> SubscribeAsync(IServiceProvider services, IOperation operation, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (services.GetService<IResumableSubscriptionHandler<TSubscription, TItem>>() is not { } resumable)
        {
            // A position given to a handler that reads whole: what it reads is what is, which the reader takes afresh.
            if (context.ResumeAfter is not null)
            {
                yield return StreamMark.Reset;
            }
            await foreach (var item in services.GetRequiredService<ISubscriptionHandler<TSubscription, TItem>>().SubscribeAsync((TSubscription)operation, context, ct)
                .WithCancellation(ct))
            {
                yield return item;
            }
            yield break;
        }
        var subscription = (TSubscription)operation;
        // What it yields before its first position is what is, however soon it watches.
        var follow = services.GetRequiredService<CurrentSubscription>().Follow;
        follow.Watches = true;
        if (context.ResumeAfter is { } after)
        {
            // Its own token, cancelled however the attempt ends (gone, thrown, done), so the watches it made are let go: a
            // watch is registered as it's asked for, read or not.
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var gone = false;
            try
            {
                var replay = await resumable.ResumeAsync(subscription, after, context, attempt.Token);
                gone = replay is null;
                if (replay is not null)
                {
                    yield return StreamMark.Resumed;
                    follow.Start();
                    await foreach (var each in replay.WithCancellation(attempt.Token))
                    {
                        if (each.Kind == ResumableKind.Reset)
                        {
                            gone = true;
                            break;
                        }
                        yield return Mapped(each);
                    }
                }
            }
            finally
            {
                await attempt.CancelAsync();
            }
            if (!gone)
            {
                yield break;
            }
            yield return StreamMark.Reset;
        }
        await foreach (var each in resumable.SubscribeAsync(subscription, context, ct).WithCancellation(ct))
        {
            if (each.Kind == ResumableKind.Reset)
            {
                throw new InvalidOperationException(SubscriptionChecks.ResetOpeningAnew.Format(Name));
            }
            yield return Mapped(each);
            if (each.Kind == ResumableKind.At)
            {
                follow.Start();
            }
        }
    }

    private static object? Mapped(Resumable<TItem> each) => each.Kind == ResumableKind.At ? StreamMark.At(each.Position!) : each.Item;
}

/// <summary>What a resumable subscription's stream says beside its items, for a projection to send on.</summary>
internal sealed class StreamMark
{
    private StreamMark(StreamMarkKind kind, string? position)
    {
        Kind = kind;
        Position = position;
    }

    public StreamMarkKind Kind { get; }

    /// <summary>The handler's own position, for <see cref="StreamMarkKind.At"/>.</summary>
    public string? Position { get; }

    /// <summary>The reader's position resumed past: what follows is what changed since.</summary>
    public static readonly StreamMark Resumed = new(StreamMarkKind.Resumed, null);

    /// <summary>The reader's position isn't resumed past: what follows is what is, the reader to discard what it holds.</summary>
    public static readonly StreamMark Reset = new(StreamMarkKind.Reset, null);

    public static StreamMark At(string position) => new(StreamMarkKind.At, position);
}

internal enum StreamMarkKind
{
    Resumed,
    Reset,
    At,
}

internal sealed class OperationDescriptor<TOperation, TResult>(string name, string summary, string access, Effects effects, Idempotency idempotency,
    bool platform, bool @internal, IReadOnlyList<Attribute> metadata, IReadOnlyList<string> errors, bool callerScoped, bool unscoped, bool resultNullable,
    ScopeLevel level, Join joins = Join.None)
    : OperationDescriptor(name, summary, access, effects, idempotency, platform, @internal, metadata, errors, typeof(TOperation), typeof(TResult), callerScoped,
        unscoped, resultNullable, level, joins)
    where TOperation : class, IOperation<TResult>
{
    internal override HandleOperation HandlerOf(IServiceProvider services)
    {
        var handler = services.GetRequiredService<IOperationHandler<TOperation, TResult>>();
        return async (operation, context, ct) =>
        {
            var result = await handler.HandleAsync((TOperation)operation, context, ct);
            return result.IsSuccess ? Result<object?>.Success(result.Value) : result.Error;
        };
    }

    internal override Type HandlerType(IServiceProvider services) => services.GetRequiredService<IOperationHandler<TOperation, TResult>>().GetType();
}

/// <summary>A resolved handler, run for the operation it was resolved for.</summary>
internal delegate Task<Result<object?>> HandleOperation(IOperation operation, OperationContext context, CancellationToken ct);

/// <summary>Operations a composition contributes to the catalog: the app's, then a test's own on top.</summary>
public sealed class OperationCatalogPart(IReadOnlyList<OperationDescriptor> operations, IReadOnlyList<string>? refusals = null)
{
    internal OperationCatalogPart(IReadOnlyList<OperationDescriptor> operations, IReadOnlyList<string>? refusals, IReadOnlyList<KeyValuePair<string, string>> words)
        : this(operations, refusals) => Words = words;

    public IReadOnlyList<OperationDescriptor> Operations { get; } = operations;

    public IReadOnlyList<string> Refusals { get; } = refusals ?? [];

    /// <summary>The access words' lines this part declares, each as it was declared: the catalog made of every part judges them together.</summary>
    internal IReadOnlyList<KeyValuePair<string, string>> Words { get; } = [];
}

/// <summary>Every operation the app offers. The dispatcher, the projections and the jobs all read this one list.</summary>
public sealed class OperationCatalog
{
    private readonly FrozenDictionary<string, OperationDescriptor> _byName;
    private readonly FrozenDictionary<Type, OperationDescriptor> _byType;

    /// <param name="operations">Every operation.</param>
    /// <param name="refusals">The codes the access policy and admissions refuse with, before any operation runs (<see cref="RefusesAttribute"/>).</param>
    public OperationCatalog(IEnumerable<OperationDescriptor> operations, IEnumerable<string>? refusals)
        : this(operations, refusals, null)
    {
    }

    /// <param name="operations">Every operation.</param>
    /// <param name="refusals">The codes the access policy and admissions refuse with, before any operation runs (<see cref="RefusesAttribute"/>).</param>
    /// <param name="words">Each access word's line, as <see cref="AccessWordAttribute"/> declares it: one per word, each a word some operation declares.</param>
    public OperationCatalog(IEnumerable<OperationDescriptor> operations, IEnumerable<string>? refusals = null, IEnumerable<KeyValuePair<string, string>>? words = null)
    {
        Refusals = [.. (refusals ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        var list = operations.OrderBy(o => o.Name, StringComparer.Ordinal).ToList();
        RefuseNamedTwice(list);
        // Every contract proven against the wire where the catalog is made (a host's start, the generated catalog test), not
        // when a caller first meets it: one the wire refuses would otherwise fail its calls, and every listing of the catalog.
        Prove(list.Select(o => (o.Name, o.InputType, true, o.InputType.Assembly))
            .Concat(list.Select(o => (o.Name, o.ResultType, false, o.InputType.Assembly))));
        RefuseReadSecrets(list);
        RefuseUnheldExternal(list);
        RefuseUncacheable(list);
        RefuseUnfitQuotas(list);
        RefuseParentLevelEffects(list);
        RefuseUnfitJoins(list);
        RefuseUnfitEndings(list);
        RefuseUndiscardable(list);
        AccessWords = Described(list, [.. words ?? []]);
        _byName = list.ToFrozenDictionary(o => o.Name, StringComparer.Ordinal);
        _byType = list.ToFrozenDictionary(o => o.InputType);
        All = list;
    }

    /// <summary>
    /// Two operations sharing a name, or the MCP tool name each dot an underscore makes of it; or a module's whose tool name is
    /// longer than MCP's 64 characters: refused as the catalog is made, naming where each comes from, before a projection meets it.
    /// </summary>
    private static void RefuseNamedTwice(IReadOnlyList<OperationDescriptor> operations)
    {
        var refused = new List<string>();
        foreach (var named in operations.GroupBy(o => o.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            refused.Add(ContractChecks.NamedTwice.Format(named.Key, Origin(named.First()), Origin(named.Skip(1).First())));
        }
        foreach (var tool in operations.GroupBy(o => o.Name.Replace('.', '_'), StringComparer.Ordinal)
            .Where(g => g.Select(o => o.Name).Distinct(StringComparer.Ordinal).Count() > 1))
        {
            var (first, second) = (tool.First(), tool.First(o => o.Name != tool.First().Name));
            refused.Add(ContractChecks.ToolNamedTwice.Format(first.Name, second.Name, tool.Key, Origin(first), Origin(second)));
        }
        // A module's alone: an app's own long name is refused by the MCP server it's projected to, as it always was.
        foreach (var longer in operations.Where(o => o.Module is not null && o.Name.Length > 64))
        {
            refused.Add(ContractChecks.ToolNameTooLong.Format(longer.Name, Origin(longer), longer.Name.Replace('.', '_')));
        }
        foreach (var destructive in operations.Where(o => o.Destructive))
        {
            var why = Unfit(destructive);
            if (why is not null)
            {
                refused.Add(ContractChecks.DestructiveUnfit.Format(destructive.Name, why));
            }
        }
        static string? Unfit(OperationDescriptor d) => d.Streams ? "is a subscription" : d.ReadOnly ? "only reads"
            : d.Idempotency is not (Idempotency.Idempotent or Idempotency.Conflicts) ? $"declares Idempotency.{d.Idempotency}, so a retry a person approves again could do it twice"
            : LeveeJson.FindSecret(d.InputType, LeveeJson.Options) is { } secret ? $"its input's {secret} is a [Secret], which the approval a person reads would show"
            : null;
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused));
        }
    }

    /// <summary>Where an operation comes from, as a refusal names it: its type, its assembly, and the module of Levee's own it's one of.</summary>
    private static string Origin(OperationDescriptor operation) =>
        $"{operation.InputType.FullName} in {operation.InputType.Assembly.GetName().Name}" + (operation.Module is { } module ? $" (Levee's module {module})" : "");

    /// <param name="contracts">Each contract type, by the operation it belongs to.</param>
    /// <param name="inputs">Read from callers, so also proven to keep every value read; a result is only proven readable.</param>
    internal static void Prove(IEnumerable<(string Operation, Type Contract)> contracts, bool inputs = true) =>
        Prove(contracts.Select(c => (c.Operation, c.Contract, inputs, c.Contract.Assembly)));

    /// <param name="contracts">Each contract type by its operation, whether it's read from callers, and the assembly whose own records it may carry: the operation's.</param>
    private static void Prove(IEnumerable<(string Operation, Type Contract, bool Input, System.Reflection.Assembly Owner)> contracts)
    {
        var refused = contracts.Select(c => (c.Operation, c.Contract, Problem: Unwired(c.Contract, c.Input, c.Owner))).Where(c => c.Problem is not null).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine,
                refused.Select(c => $"{c.Operation}'s {c.Contract.Name} isn't one the contract wire carries: {c.Problem}")));
        }
    }

    /// <summary>LEVEE116 again, for an assembly the build didn't judge.</summary>
    private static void RefuseReadSecrets(IEnumerable<OperationDescriptor> operations)
    {
        var refused = operations.Where(o => o.ReadOnly).Select(o => (o.Name, o.Streams, Secret: LeveeJson.FindSecret(o.ResultType, LeveeJson.Options)))
            .Where(o => o.Secret is not null).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused.Select(o =>
                ContractChecks.ReadAnswersSecret.Format(o.Name, o.Streams ? "item" : "result", o.Secret))));
        }
    }

    /// <summary>LEVEE105 again, for an assembly the build didn't judge.</summary>
    private static void RefuseUnheldExternal(IEnumerable<OperationDescriptor> operations)
    {
        var refused = operations.Where(o => o.Effects.HasFlag(Effects.External) && o.Idempotency != Idempotency.Idempotent).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused.Select(o => ContractChecks.ExternalUnheld.Format(o.Name, o.Idempotency))));
        }
    }

    /// <summary>LEVEE121 again, for an assembly the build didn't judge: what's kept is a read's result, never the platform's.</summary>
    private static void RefuseUncacheable(IEnumerable<OperationDescriptor> operations)
    {
        var refused = operations.Where(o => o.Cached is not null)
            .Select(o => (o.Name, Why: Uncacheable.Of(o.Streams, !o.ReadOnly, o.Platform, o.Cached!.Seconds, LeveeJson.FindSecret(o.InputType, LeveeJson.Options),
                o.Cached.AcrossScopes, o.Unscoped, o.Cached.Shared)))
            .Where(o => o.Why is not null).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused.Select(o => ReadCacheChecks.Uncacheable.Format(o.Name, o.Why!.Value.Why, o.Why.Value.Fix))));
        }
    }

    /// <summary>A quota that can't be counted as declared, or one quota declared two ways.</summary>
    private static void RefuseUnfitQuotas(IReadOnlyList<OperationDescriptor> operations)
    {
        var refused = operations.Select(Quotas.Unfit).OfType<string>().Concat(Quotas.Disagreeing(operations)).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused));
        }
    }

    /// <summary>LEVEE124 again, for an assembly the build didn't judge.</summary>
    private static void RefuseParentLevelEffects(IEnumerable<OperationDescriptor> operations)
    {
        var refused = operations.Where(o => o.Level == ScopeLevel.Parent)
            .Select(o => (o.Name, Why: ParentLevel.Refusal(o.Streams, !o.ReadOnly, o.Cached is not null, typeof(IParentScopedOperation).IsAssignableFrom(o.InputType),
                o.Effects.HasFlag(Effects.External))))
            .Where(o => o.Why is not null).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused.Select(o => ContractChecks.ParentLevelActs.Format(o.Name, o.Why!.Value.Why, o.Why.Value.Fix))));
        }
    }

    /// <summary>LEVEE129 again, for an assembly the build didn't judge.</summary>
    private static void RefuseUnfitJoins(IEnumerable<OperationDescriptor> operations)
    {
        var refused = operations.Where(o => o.Joins != Join.None)
            .Select(o => (o.Name, o.Joins, Why: JoinFit.Refusal(o.Streams, o.Effects.HasFlag(Effects.Write),
                typeof(IScopedOperation).IsAssignableFrom(o.InputType) && !o.Platform && !o.Unscoped && !o.CallerScoped && o.Level == ScopeLevel.Partition,
                typeof(IParentScopedOperation).IsAssignableFrom(o.InputType) && !typeof(IScopedOperation).IsAssignableFrom(o.InputType) && !o.Platform && !o.Unscoped
                    && !o.CallerScoped && o.Level == ScopeLevel.Parent,
                o.Joins == Join.Found)))
            .Where(o => o.Why is not null).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused.Select(o => ContractChecks.JoinUnfit.Format(o.Name, o.Joins, o.Why!.Value.Why, o.Why.Value.Fix))));
        }
    }

    /// <summary>LEVEE293 again, for an assembly the build didn't judge.</summary>
    private static void RefuseUnfitEndings(IEnumerable<OperationDescriptor> operations)
    {
        var refused = operations.Where(o => o.EndsPartition)
            .Select(o => (o.Name, Why: EndFit.Refusal(o.Streams, o.Effects.HasFlag(Effects.Write),
                !o.Platform && !o.Unscoped && o.Level == ScopeLevel.Partition && (o.CallerScoped || typeof(IScopedOperation).IsAssignableFrom(o.InputType)),
                o.Joins != Join.None)))
            .Where(o => o.Why is not null).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused.Select(o => ContractChecks.EndUnfit.Format(o.Name, o.Why!.Value.Why, o.Why.Value.Fix))));
        }
    }

    /// <summary>LEVEE123 again, for an assembly the build didn't judge.</summary>
    private static void RefuseUndiscardable(IReadOnlyList<OperationDescriptor> operations)
    {
        if (JobDiscards.Refusals(operations).ToList() is { Count: > 0 } refused)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused));
        }
    }

    /// <summary>LEVEE154 again, for an assembly the build didn't judge: each word's one line, of a word some operation declares.</summary>
    private static FrozenDictionary<string, string> Described(IReadOnlyList<OperationDescriptor> operations, IReadOnlyList<KeyValuePair<string, string>> words)
    {
        var declared = operations.Select(o => o.Access).ToHashSet(StringComparer.Ordinal);
        var refused = words.Select(w => AccessLines.Unfit(w.Key, w.Value) is { } why ? ContractChecks.WordUnfit.Format(string.IsNullOrWhiteSpace(w.Key) ? "<your.access>" : w.Key, why) : null)
            .Concat(words.GroupBy(w => w.Key, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => ContractChecks.WordDescribedTwice.Format(g.Key, g.Count())))
            .Concat(words.Select(w => w.Key).Distinct(StringComparer.Ordinal).Where(w => !declared.Contains(w)).Select(w => ContractChecks.WordUndeclared.Format(w)))
            .OfType<string>().ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, refused));
        }
        return words.ToFrozenDictionary(w => w.Key, w => w.Value, StringComparer.Ordinal);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, string?> Readable = new();

    /// <summary>
    /// Why <paramref name="type"/> isn't one the contract wire reads back as it wrote it, or null: the contract language, its
    /// records from any assembly. What a value kept to be read again later (a process step's result) is held to.
    /// </summary>
    internal static string? Unreadable(Type type) => Readable.GetOrAdd(type, t => Unwired(t, input: true, owner: null));

    private static string? Unwired(Type type, bool input, System.Reflection.Assembly? owner)
    {
        try
        {
            LeveeJson.Schema(type);
            return Outside(type, input, owner);
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// A type's full metadata name, as <see cref="ContractLanguage"/> names the framework's, or null for a type of the app's (a
    /// roled assembly's): the generator reads the same from the symbol, so the two can't name a type apart.
    /// </summary>
    private static string? MetadataName(Type type) =>
        type.Assembly.IsDefined(typeof(LeveeRoleAttribute), inherit: false) ? null : (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName;

    private static string?[] Retired(Type type) => [.. type.GetCustomAttributes(typeof(RetiredAttribute), inherit: false).Cast<RetiredAttribute>().Select(r => r.Name)];

    /// <summary>Whether another project's contract may carry the record: a <see cref="SharedRecordAttribute"/> of a Contracts project.</summary>
    private static bool Lent(Type type) => type.IsDefined(typeof(SharedRecordAttribute), inherit: false)
        && type.Assembly.GetCustomAttributes(typeof(LeveeRoleAttribute), inherit: false).Cast<LeveeRoleAttribute>().Any(r => r.Role == "Contracts");

    /// <summary>
    /// The first type a contract carries outside the contract language, with why, or null: LEVEE104's rule again, from the wire's
    /// own metadata, for whatever the build didn't see. Values, lists and dictionaries of them, plain positional records (every
    /// member a parameter, no other constructor, no JSON attribute, no base but the choice naming them), and a choice of them.
    /// </summary>
    private static string? Outside(Type root, bool input, System.Reflection.Assembly? owner)
    {
        const System.Reflection.BindingFlags Instance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        static bool Json(Attribute attribute) => attribute is System.Text.Json.Serialization.JsonAttribute;
        var seen = new HashSet<Type>();
        var next = new Stack<Type>([root]);
        while (next.TryPop(out var type))
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            var name = MetadataName(type);
            if (!seen.Add(type))
            {
                continue;
            }
            if (type.IsEnum)
            {
                var fields = type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                // JsonStringEnumMemberName isn't a JsonAttribute: one of System.Text.Json's is one by where it, or what it derives from, is declared.
                static bool Serializers(object attribute)
                {
                    for (var t = attribute.GetType(); t is not null; t = t.BaseType)
                    {
                        if (t.Namespace == "System.Text.Json.Serialization")
                        {
                            return true;
                        }
                    }
                    return false;
                }
                var json = type.GetCustomAttributes(inherit: false).Concat(fields.SelectMany(f => f.GetCustomAttributes(inherit: false))).FirstOrDefault(Serializers);
                if (ContractLanguage.EnumProblem(type.IsDefined(typeof(FlagsAttribute), inherit: false), json?.GetType().Name,
                        [.. fields.Select(f => (f.Name, f.GetRawConstantValue(), JsonNamingPolicy.CamelCase.ConvertName(f.Name)))]) is { } problem)
                {
                    return $"{type.Name} {problem} (LEVEE104).";
                }
                continue;
            }
            if (name is not null && (ContractLanguage.Scalars.Contains(name)
                    || type.Assembly == typeof(OperationCatalog).Assembly && !type.IsNested && ContractLanguage.LeveeRecords.Contains(name))
                || LeveeJson.IsValueObject(type))
            {
                continue;
            }
            if (type.IsArray)
            {
                if (type.GetArrayRank() != 1)
                {
                    return ContractChecks.ManyDimensionalArray.Format(type.Name);
                }
                next.Push(type.GetElementType()!);
                continue;
            }
            if (type.IsGenericType && name is not null && ContractLanguage.Collections.Contains(name))
            {
                var arguments = type.GetGenericArguments();
                if (arguments.Length == 2 && !(arguments[0].IsEnum || MetadataName(arguments[0]) is { } key && ContractLanguage.Key(key)))
                {
                    return ContractChecks.DictionaryKey.Format(type.Name, arguments[0].Name);
                }
                foreach (var argument in arguments)
                {
                    next.Push(argument);
                }
                continue;
            }
            // A record: the compiler gives each one <Clone>$.
            if (!type.IsClass || type.GetMethod("<Clone>$") is null || type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
            {
                return ContractChecks.NotInLanguage.Format(type.Name);
            }
            if (owner is not null && type.Assembly != owner && !Lent(type))
            {
                return ContractChecks.NotOwnRecord.Format(type.Name, type.Assembly.GetName().Name);
            }
            var info = LeveeJson.Options.GetTypeInfo(type);
            if (type.GetCustomAttributes(inherit: false).OfType<Attribute>().FirstOrDefault(a => Json(a) && !(type.IsAbstract && a is System.Text.Json.Serialization.JsonDerivedTypeAttribute)) is { } attribute)
            {
                return ContractChecks.JsonAttribute.Format(type.Name, attribute.GetType().Name.Replace("Attribute", "", StringComparison.Ordinal));
            }
            if (type.IsAbstract)
            {
                if (ContractLanguage.RetiredProblem(choice: true, Retired(type), []) is { } retiredChoice)
                {
                    return $"{type.Name} {retiredChoice} (LEVEE104).";
                }
                if (type.BaseType != typeof(object) || info.Properties.Count > 0 || info.PolymorphismOptions is not { DerivedTypes.Count: > 0 } choice
                    || choice.DerivedTypes.Any(d => d.TypeDiscriminator is null || d.DerivedType.BaseType != type))
                {
                    return ContractChecks.NotAChoice.Format(type.Name);
                }
                foreach (var derived in choice.DerivedTypes)
                {
                    var shape = derived.DerivedType.IsEnum ? ContractLanguage.Shape.Enum
                        : LeveeJson.IsValueObject(derived.DerivedType) ? ContractLanguage.Shape.Value
                        : derived.DerivedType.IsAbstract ? ContractLanguage.Shape.Choice
                        : ContractLanguage.Shape.Record;
                    if (ContractLanguage.CaseProblem(derived.DerivedType.Name, shape) is { } uncased)
                    {
                        return $"{type.Name} {uncased} (LEVEE104).";
                    }
                    next.Push(derived.DerivedType);
                }
                continue;
            }
            if (type.BaseType != typeof(object) && !(type.BaseType is { IsAbstract: true } choiceOf
                && choiceOf.GetCustomAttributes(inherit: false).OfType<System.Text.Json.Serialization.JsonDerivedTypeAttribute>().Any(d => d.DerivedType == type)))
            {
                return ContractChecks.RecordBase.Format(type.Name, type.BaseType!.Name);
            }
            // Every member is a parameter of its one constructor (the compiler's copy constructor aside), a public one the wire
            // can call, and nothing else.
            var constructors = type.GetConstructors(Instance).Where(c => !(c.GetParameters() is [var only] && only.ParameterType == type)).ToList();
            // A public field the serializer doesn't write is a value the wire loses; a parameter no member writes, one it can't read back.
            if (constructors is not [{ IsPublic: true } constructor] || constructor.GetParameters().Length != info.Properties.Count
                || info.Properties.Any(p => p.AssociatedParameter is null || JsonMember(p.AttributeProvider))
                || type.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public).Length > 0)
            {
                return ContractChecks.NotPositional.Format(type.Name);
            }
            if (ContractLanguage.RetiredProblem(choice: false, Retired(type), [.. info.Properties.Select(p => (p.AssociatedParameter!.Name, p.Name))]) is { } retired)
            {
                return $"{type.Name} {retired} (LEVEE104).";
            }
            foreach (var member in info.Properties)
            {
                if (Unwritable(type, member) is { } problem)
                {
                    return problem;
                }
                next.Push(member.PropertyType);
            }
        }
        return null;
    }

    /// <summary>
    /// Why a member's default isn't one the wire writes and reads back as itself, or null: what a caller who leaves the member
    /// out is read as must be a value the catalog can show and the wire can answer again.
    /// </summary>
    private static string? Unwritable(Type record, System.Text.Json.Serialization.Metadata.JsonPropertyInfo member)
    {
        if (member.AssociatedParameter is not { HasDefaultValue: true } parameter)
        {
            return null;
        }
        var value = parameter.DefaultValue;
        var type = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
        if (value is not null && type.IsEnum && !type.IsInstanceOfType(value))
        {
            value = Enum.ToObject(type, value);
        }
        if (value is null)
        {
            return parameter.IsNullable ? null : ContractChecks.DefaultNull.Format(record.Name, parameter.Name);
        }
        try
        {
            var written = JsonSerializer.SerializeToElement(value, member.PropertyType, LeveeJson.Options);
            return Equals(written.Deserialize(member.PropertyType, LeveeJson.Options), value)
                ? null
                : ContractChecks.DefaultChanged.Format(record.Name, parameter.Name, value, written.GetRawText());
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return ContractChecks.DefaultUnwritable.Format(record.Name, parameter.Name, e.Message);
        }
    }

    private static bool JsonMember(System.Reflection.ICustomAttributeProvider? member) =>
        member?.GetCustomAttributes(inherit: false).OfType<System.Text.Json.Serialization.JsonAttribute>().Any(a => !ContractLanguage.MemberAttributes.Contains(a.GetType().Name)) == true;

    public IReadOnlyList<OperationDescriptor> All { get; }

    /// <summary>What any operation may be refused with before it runs: the access policy's and admissions' declared codes.</summary>
    public IReadOnlyList<string> Refusals { get; }

    /// <summary>Each described access word's line, by the word: what the consent page and OpenAPI show.</summary>
    internal FrozenDictionary<string, string> AccessWords { get; }

    /// <summary>Every access word some operation declares.</summary>
    internal FrozenSet<string> Words => _words ??= All.Select(o => o.Access).ToFrozenSet(StringComparer.Ordinal);

    private FrozenSet<string>? _words;

    public OperationDescriptor? Find(string name) => _byName.GetValueOrDefault(name);

    public OperationDescriptor? Find(Type inputType) => _byType.GetValueOrDefault(inputType);
}
