namespace Levee.Testing;

/// <summary>
/// What the dispatcher asks an app's <see cref="IAccessPolicy"/>, for the policy's own tests: the policy is the app's, so no
/// rule of Levee's can know its tenancy, and its tests are what fail when a grant stops comparing the caller's tenant with
/// the scope.
/// </summary>
public static class AccessRequests
{
    /// <summary>
    /// A request for an operation declaring <paramref name="access"/>, sent by <paramref name="principal"/> in
    /// <paramref name="scope"/>: a tenant's (<c>new WorkScope("acme", ReadOnly: true)</c>), every tenant's
    /// (<c>new WorkScope(null, ReadOnly: true)</c>) or no one's (<c>new WorkScope(null, ReadOnly: true) { Unscoped = true }</c>).
    /// A read-only scope is a read's, any other a write's.
    /// </summary>
    public static AccessRequest For(string access, Principal principal, WorkScope scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(access);
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(scope);
        var descriptor = new OperationDescriptor<Asked, Unit>(Name, "An access policy's own test.", access, scope.ReadOnly ? Effects.Read : Effects.Write,
            scope.ReadOnly ? Idempotency.Safe : Idempotency.Idempotent, platform: scope.Platform, @internal: false, metadata: [], errors: [],
            callerScoped: false, unscoped: scope.Unscoped, resultNullable: false);
        return new AccessRequest(principal, descriptor, new Asked(), scope);
    }

    /// <summary>The operation each request is for, by name.</summary>
    public const string Name = "access.test";

    private sealed record Asked : IOperation<Unit>;
}
