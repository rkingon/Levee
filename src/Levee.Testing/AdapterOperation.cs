namespace Levee.Testing;

/// <summary>
/// An operation's handler, as a test of an adapter alone runs one: what an adapter's keyed or state-changing vendor actions
/// are sent from in production (an <see cref="Effects.External"/> operation's handler), so its test sends them over a
/// <see cref="VendorWire"/> as production does, its key held as there and on each <see cref="VendorSend"/>. Levee.Testing
/// is a test's alone (LEVEE002), so nothing that ships runs code this way.
/// </summary>
public static class AdapterOperation
{
    /// <summary>
    /// Runs what follows, until disposed, as the handler of an operation declaring <paramref name="effects"/>, sent by the
    /// system in no tenant's scope: a billed send is recorded under it by <c>AddLeveeBilledSendRecorder</c>'s recorder.
    /// </summary>
    public static IDisposable Enter(Effects effects = Effects.Write | Effects.External)
    {
        var descriptor = new OperationDescriptor<Tested, Unit>(Name, "An adapter's own test.", "test", effects,
            effects == Effects.Read ? Idempotency.None : Idempotency.Idempotent, platform: false, @internal: true, metadata: [], errors: [],
            callerScoped: false, unscoped: true, resultNullable: false, ScopeLevel.Partition);
        var context = new OperationContext(new SystemPrincipal("adapter-test"), descriptor, new WorkScope(null, ReadOnly: effects == Effects.Read) { Unscoped = true },
            DateTimeOffset.UtcNow);
        return AmbientOperation.Enter(context);
    }

    /// <summary>The operation the adapter's test runs as, by its name in a billed send's record.</summary>
    public const string Name = "adapter.test";

    private sealed record Tested : IOperation<Unit>;
}
