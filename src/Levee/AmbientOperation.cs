namespace Levee;

/// <summary>
/// The operation whose handler is running, one that answers once or a subscription between its pulls, wherever its awaits
/// lead: into an adapter's <c>HttpClient</c> handlers, which run in a DI scope of their own and can't take its context.
/// Internal on purpose: what an app's code knows of its operation is what the context it's handed says, so only Levee's own
/// packages read this.
/// </summary>
internal static class AmbientOperation
{
    // A holder, emptied as the handler ends, rather than the context itself: a task the handler started captured this
    // AsyncLocal's value, and would otherwise go on seeing the operation after it ended (IHttpContextAccessor's pattern).
    private static readonly AsyncLocal<Holder?> Running = new();

    public static ICallContext? Current => Running.Value?.Context;

    /// <summary>
    /// Whether a call's checks are running (its access policy, its admissions, an authorization asked alone): no operation is
    /// current, and what they send is bounded as a read's is, since a check has no effects.
    /// </summary>
    public static bool Checking => Running.Value is { Checking: true };

    /// <summary>
    /// Makes <paramref name="context"/> current until the result is disposed, and the one before it current again after: around
    /// a handler's code, and nothing else of the call's.
    /// </summary>
    public static Restore Enter(ICallContext context)
    {
        var outer = Running.Value;
        var holder = new Holder { Context = context };
        Running.Value = holder;
        return new Restore(outer, holder);
    }

    /// <summary>
    /// Makes no operation current until the result is disposed, for a call of its own whose handler hasn't run yet: what runs
    /// meanwhile is its checks.
    /// </summary>
    public static Restore Suspend()
    {
        var outer = Running.Value;
        var holder = new Holder { Checking = true };
        Running.Value = holder;
        return new Restore(outer, holder);
    }

    internal sealed class Holder
    {
        public ICallContext? Context { get; set; }

        public bool Checking { get; set; }
    }

    public readonly struct Restore(Holder? outer, Holder ended) : IDisposable
    {
        public void Dispose()
        {
            ended.Context = null;
            ended.Checking = false;
            Running.Value = outer;
        }
    }
}
