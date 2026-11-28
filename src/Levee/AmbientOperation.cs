namespace Levee;

/// <summary>
/// The operation whose handler is running, wherever its awaits lead: into an adapter's <c>HttpClient</c> handlers, which run
/// in a DI scope of their own and can't take its <see cref="OperationContext"/>. Internal on purpose: what an app's code knows
/// of its operation is what the context it's handed says, so only Levee's own packages read this.
/// </summary>
internal static class AmbientOperation
{
    // A holder, emptied as the handler ends, rather than the context itself: a task the handler started captured this
    // AsyncLocal's value, and would otherwise go on seeing the operation after it ended (IHttpContextAccessor's pattern).
    private static readonly AsyncLocal<Holder?> Running = new();

    public static OperationContext? Current => Running.Value?.Context;

    /// <summary>Makes <paramref name="context"/> current until the result is disposed, and the one before it current again after.</summary>
    public static Restore Enter(OperationContext context)
    {
        var outer = Running.Value;
        var holder = new Holder { Context = context };
        Running.Value = holder;
        return new Restore(outer, holder);
    }

    internal sealed class Holder
    {
        public OperationContext? Context { get; set; }
    }

    public readonly struct Restore(Holder? outer, Holder ended) : IDisposable
    {
        public void Dispose()
        {
            ended.Context = null;
            Running.Value = outer;
        }
    }
}
