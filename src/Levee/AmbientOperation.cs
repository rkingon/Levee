namespace Levee;

/// <summary>
/// The operation whose handler is running, wherever its awaits lead: into an adapter's <c>HttpClient</c> handlers, which run
/// in a DI scope of their own and can't take its <see cref="OperationContext"/>. Internal on purpose: what an app's code knows
/// of its operation is what the context it's handed says, so only Levee's own packages read this.
/// </summary>
internal static class AmbientOperation
{
    private static readonly AsyncLocal<OperationContext?> Running = new();

    public static OperationContext? Current => Running.Value;

    /// <summary>Makes <paramref name="context"/> current until the result is disposed, and the one before it current again after.</summary>
    public static Restore Enter(OperationContext context)
    {
        var outer = Running.Value;
        Running.Value = context;
        return new Restore(outer);
    }

    public readonly struct Restore(OperationContext? outer) : IDisposable
    {
        public void Dispose() => Running.Value = outer;
    }
}
