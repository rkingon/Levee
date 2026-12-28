namespace Levee;

/// <summary>
/// What of a call is running, wherever its awaits lead: an operation's handler (one that answers once, or a subscription's
/// between its pulls), into an adapter's <c>HttpClient</c> handlers, which run in a DI scope of their own and can't take its
/// context; or a call's checks. Internal on purpose: what an app's code knows of its operation is what the context it's handed
/// says, so only Levee's own packages read this.
/// </summary>
internal static class AmbientOperation
{
    // A holder, ended as what it holds ends, rather than the context itself: a task started inside captured this AsyncLocal's
    // value, and would otherwise go on seeing the operation after it ended (IHttpContextAccessor's pattern). Ended, it says so,
    // so such a task is told from a call sent by no one at all.
    private static readonly AsyncLocal<Holder?> Running = new();

    // A vendor's delivery's caller, across its hook's awaits, where no handler runs: a task the hook left running still sends for
    // the delivery, so unlike a handler's it isn't ended as the hook returns.
    private static readonly AsyncLocal<HookHolder?> Hook = new();

    private static readonly AsyncLocal<OperationContext?> Checked = new();

    // A source's filter, before its delivery is kept: unlike a handler's holder, never ended, so a check, a handler or a task
    // either left running past the filter's timeout still reads only.
    private static readonly AsyncLocal<InboundFiltering?> Filter = new();

    /// <summary>The source's filter this flow runs for, whatever runs in it: it reads, and writes, enqueues and sends to no vendor.</summary>
    public static InboundFiltering? Filtering => Filter.Value;

    /// <summary>Makes what runs from here, until the result is disposed, <paramref name="filtering"/>'s.</summary>
    public static FilterRestore Filters(InboundFiltering filtering)
    {
        var outer = Filter.Value;
        Filter.Value = filtering;
        return new FilterRestore(outer);
    }

    /// <summary>
    /// The call what a check sends is part of, holding no authority of it: the call an admission admits, or what sent the call a
    /// policy checks. What that call keeps depends on it.
    /// </summary>
    public static OperationContext? CheckedFor
    {
        get => Checked.Value;
        set => Checked.Value = value;
    }

    /// <summary>The handler running, or null: none, a check, or one that has ended.</summary>
    public static ICallContext? Current => Running.Value is { State: State.Handler } holder ? holder.Context : null;

    /// <summary>
    /// Who the running handler's call is, as the dispatcher observed it (how it came in, how its caller was established): what a
    /// vendor's send is metered as. Null where no handler runs; a context entered without one (an adapter's test) is the app's.
    /// </summary>
    public static ProviderCaller? Metered => Running.Value is { State: State.Handler, Context: { } context } holder
        ? holder.Caller ?? new ProviderCaller(context.Principal, context.Scope, context.Descriptor.Name, Entry.App, null)
        : null;

    /// <summary>
    /// Whether a check is running (an access policy, an admission), or the dispatcher's own code around a call's checks and
    /// its handler: no operation is current, and what's sent from there is bounded as a read's is, since a check has no effects.
    /// </summary>
    public static bool Checking => Running.Value is { State: State.Checking };

    /// <summary>Whether what runs is a task a handler or a check left running after it ended: it acts for no call.</summary>
    public static bool Expired => Running.Value is { State: State.Ended };

    /// <summary>Whether anything of a call is running here, or ran and left this flow running: a handler, a check, or a task either left.</summary>
    public static bool InCall => Running.Value is not null;

    /// <summary>
    /// Who what's sent now is sent for, for holding a vendor's delivery to its caller (<c>Dispatcher.HoldToDelivery</c>): the
    /// running handler's caller, a stream's included, named by its operation; or, where nothing of a call runs, the caller of
    /// the delivery whose hook it is (<see cref="Deliver"/>), a task the hook left running included, which sends for it still.
    /// Null in a check, or a task a handler or a check left running.
    /// </summary>
    public static (Principal Principal, string Name)? Caller => Running.Value switch
    {
        { State: State.Handler, Context: { } context } => (context.Principal, context.Descriptor.Name),
        null => Hook.Value is { } hook ? (hook.Caller, hook.Name) : null,
        _ => null,
    };

    /// <summary>
    /// Makes <paramref name="caller"/> the caller what <paramref name="name"/> (a delivery's hook, a poll's, a process a delivery
    /// started) sends outside any handler is sent for, until the result is disposed.
    /// </summary>
    public static HookRestore Deliver(Principal caller, string name)
    {
        var outer = Hook.Value;
        var hook = new HookHolder(caller, name);
        Hook.Value = hook;
        return new HookRestore(outer);
    }

    /// <summary>
    /// Makes <paramref name="context"/> current until the result is disposed, and what ran before it current again after: around
    /// a handler's code, and nothing else of the call's.
    /// </summary>
    public static Restore Enter(ICallContext context, ProviderCaller? caller = null) => Hold(new Holder(State.Handler, context) { Caller = caller });

    /// <summary>
    /// Makes no operation current until the result is disposed, for a call of its own whose handler hasn't run yet: what runs
    /// meanwhile is the dispatcher's, its checks each in a holder of its own (<see cref="Check"/>).
    /// </summary>
    public static Restore Suspend() => Hold(new Holder(State.Checking, context: null));

    /// <summary>
    /// Around one check's own code (an access policy's decision, one admission's), ended as it returns: a task it started and
    /// left running acts for no call from then on, not as a check until the whole call ends.
    /// </summary>
    public static Restore Check() => Hold(new Holder(State.Checking, context: null));

    /// <summary>
    /// Starts <paramref name="work"/> on the pool as no call's: what it sends is a call of its own, sent by no one (an outcome
    /// recorder's write, after its operation committed or rolled back), never bounded as the check or handler that started it.
    /// </summary>
    public static Task Detached(Func<Task> work)
    {
        var outer = Running.Value;
        var hook = Hook.Value;
        var checkedFor = Checked.Value;
        var filtering = Filter.Value;
        Running.Value = null;
        Hook.Value = null;
        Checked.Value = null;
        Filter.Value = null;
        // Nor is what it runs part of the call's dev trace: an outcome recorder's statements are its own.
        var captured = DevCapture.Enter(null);
        // Nor any step's: what it reports is no one's.
        using var unstepped = StepMetering.Without();
        try
        {
            // Nor the long step's it was started in: it acts for no step either.
            return LongStep.Without(() => Task.Run(work, CancellationToken.None));
        }
        finally
        {
            captured?.Dispose();
            Running.Value = outer;
            Hook.Value = hook;
            Checked.Value = checkedFor;
            Filter.Value = filtering;
        }
    }

    private static Restore Hold(Holder holder)
    {
        var outer = Running.Value;
        Running.Value = holder;
        return new Restore(outer, holder);
    }

    internal enum State
    {
        Handler,
        Checking,
        Ended,
    }

    internal sealed class Holder(State state, ICallContext? context)
    {
        public State State { get; set; } = state;

        public ICallContext? Context { get; } = context;

        public ProviderCaller? Caller { get; init; }
    }

    public readonly struct Restore(Holder? outer, Holder ended) : IDisposable
    {
        public void Dispose()
        {
            ended.State = State.Ended;
            Running.Value = outer;
        }
    }

    internal sealed class HookHolder(Principal caller, string name)
    {
        public Principal Caller { get; } = caller;

        public string Name { get; } = name;
    }

    public readonly struct HookRestore(HookHolder? outer) : IDisposable
    {
        public void Dispose() => Hook.Value = outer;
    }

    public readonly struct FilterRestore(InboundFiltering? outer) : IDisposable
    {
        public void Dispose() => Filter.Value = outer;
    }
}
