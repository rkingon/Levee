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

    /// <summary>Makes no operation current until the result is disposed: for a call of its own, whose handler hasn't run yet.</summary>
    public static Restore Suspend()
    {
        var outer = Running.Value;
        Running.Value = null;
        return new Restore(outer, ended: null);
    }

    internal sealed class Holder
    {
        public ICallContext? Context { get; set; }
    }

    public readonly struct Restore(Holder? outer, Holder? ended) : IDisposable
    {
        public void Dispose()
        {
            ended?.Context = null;
            Running.Value = outer;
        }
    }
}
