namespace Levee;

/// <summary>
/// The installation's secret a vendor's idempotency key is made under (<c>Acts.ByKey</c>): one per database and schema, made
/// once with it and never changed, so every Host of every release makes one send's key the same. Levee.EntityFrameworkCore's,
/// registered by <c>AddLeveePostgres</c>, reads it beside the operation's unit; Levee.Testing's is a fixed one, for a test of
/// an adapter alone.
/// </summary>
internal interface IVendorKeyring
{
    /// <summary>The secret for where <paramref name="call"/>'s data is; or why it couldn't be read, in which case nothing is sent.</summary>
    Task<Result<byte[]>> SecretAsync(ICallContext call, CancellationToken ct);
}

/// <summary>
/// A provider's keyed actions whose key is made under the installation's secret, registered by Levee.Http as its typed client
/// is: what the database's start check knows a keyed send will need, before the first one is sent.
/// </summary>
internal sealed record KeyedActions(string Provider, IReadOnlyList<string> Actions);

internal static class VendorKeyChecks
{
    public static readonly RunTimeCheck NoKeyring = new("Vendor calls",
        "{0} {1} is keyed, and its key is made under the installation's secret, which nothing registered here reads, so it isn't sent. "
        + "Fix: compose the app with its store, AddLeveePostgres<<YourDbContext>>(...); in a test of an adapter alone, register its wire, services.AddLeveeVendorWire(\"{0}\").");
}
