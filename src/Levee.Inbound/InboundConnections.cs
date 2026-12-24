using Microsoft.Extensions.DependencyInjection;

namespace Levee.Inbound;

/// <summary>
/// A connection as Levee reads it: who its deliveries run as, where, and, as one is accepted, what verifies it. Owned when the
/// material's keys are Levee's own, opened for this delivery alone, so they're cleared once it's verified.
/// </summary>
internal sealed record Connected(Principal Caller, InboundBinding Binding, InboundMaterial? Material, bool Owned)
{
    /// <summary>The root it's a row of; null for one from settings.</summary>
    public InboundRoot? Root { get; init; }

    /// <summary>The row's key; empty for one from settings.</summary>
    public Guid Key { get; init; }

    /// <summary>The row's OAuth grant as a poll binds to it; null where its type keeps none, or for one from settings.</summary>
    public RootGrant? Grant { get; init; }
}

/// <summary>A child of a connection as Levee lists it: its root's key, the vendor's name for it, and when its age counts from.</summary>
internal sealed record PolledChild(Guid Root, string Name, DateTimeOffset? Age);

/// <summary>
/// The app's store, reading a root a source connects from (Postgres's): inside a read-only unit of Levee's own, as the
/// platform, so the row is found whatever its table's isolation, and the binding then taken from that isolation.
/// </summary>
internal interface IInboundRoots
{
    /// <summary>
    /// Whether the root's table is held by holder (<c>EnableScopeHolderIsolation</c>), as proven: its rows are then found only in a
    /// unit reaching every holder, and its keys opened only in one holding the row's own holder. Proven in this transaction when
    /// <paramref name="fresh"/>, never taken from what this process proved before: a listing that sweeps what it doesn't list never
    /// takes a table held since for one that isn't.
    /// </summary>
    Task<bool> HeldAsync(string source, InboundRoot root, bool fresh, CancellationToken ct);

    /// <summary>
    /// The connection the root keyed <paramref name="key"/> is; null when there's none (no row, one <c>where</c> leaves out,
    /// or, as a webhook's, no key set, or no usable key as one is accepted). Its keys are opened only when <paramref name="accepting"/>,
    /// and only where the unit may open its row's (<c>HeldOpen</c>); they're required only when <paramref name="keyed"/>. When <paramref name="locking"/>, the row is held for share until
    /// the transaction ends, before anything of it is read, so it can't change under what's decided from it. Bound otherwise than
    /// <paramref name="expected"/>, when given (what it was found as, reaching every holder), it's no connection, and nothing of it is opened.
    /// </summary>
    Task<Connected?> ReadAsync(string source, InboundRoot root, Guid key, bool accepting, bool keyed, bool locking, CancellationToken ct, InboundBinding? expected = null);

    /// <summary>Every connection of the root <c>where</c> takes, key set or not: what a poll's fan-out reaches.</summary>
    Task<IReadOnlyList<(Guid Key, InboundBinding Binding)>> ListAsync(string source, InboundRoot root, CancellationToken ct);

    /// <summary>
    /// The rows of the root keyed by any of <paramref name="keys"/> that stand, whatever <c>where</c> makes of them, each with the
    /// binding it reads to and its grant: what a cursor is kept for while its root is out of the filter.
    /// </summary>
    Task<IReadOnlyList<(Guid Key, InboundBinding Binding, RootGrant? Grant)>> StandingAsync(string source, InboundRoot root, IReadOnlyCollection<Guid> keys, CancellationToken ct);

    /// <summary>The root's table as its connections' namespaces begin (<c>&lt;schema&gt;.&lt;table&gt;</c>): what a kept delivery is resolved to its root by.</summary>
    Task<string> RowAsync(string source, InboundRoot root, CancellationToken ct);

    /// <summary>The children of <paramref name="roots"/> the root's <c>PolledPer</c> takes, each whose owner fits its root's binding, a name once.</summary>
    Task<IReadOnlyList<PolledChild>> ChildrenAsync(string source, InboundRoot root, IReadOnlyList<(Guid Key, InboundBinding Binding)> roots, CancellationToken ct);

    /// <summary>
    /// The child <paramref name="child"/> of the connection keyed <paramref name="key"/>, bound as <paramref name="binding"/>, while
    /// <c>where</c> takes it and its owner fits; null otherwise. When <paramref name="locking"/>, its rows are held for share until
    /// the transaction ends.
    /// </summary>
    Task<PolledChild?> ChildAsync(string source, InboundRoot root, Guid key, InboundBinding binding, string child, bool locking, CancellationToken ct);
}

/// <summary>
/// A connection as the module reads it for an acceptance, a poll, a held socket or a kept delivery's processing: through the
/// app's store (<see cref="IInboundRoots"/>), in units of Levee's own as the platform.
/// </summary>
internal static class InboundConnections
{
    private static readonly SystemPrincipal Reader = new("levee.inbound");

    /// <summary>The root a poll job names: by its name, or, unnamed, the source's only root; null when there's no such root.</summary>
    public static InboundRoot? PolledRoot(this InboundSource source, string? name) =>
        name is null ? source.Options.Root : source.Options.Roots.FirstOrDefault(r => r.Name == name);

    /// <summary>
    /// The connection the route named: the app's own <see cref="InboundOptions.Connect"/>, or the row of <paramref name="root"/>
    /// Levee reads, in a read-only transaction of its own as the platform, one snapshot throughout; its keys opened only when
    /// <paramref name="accepting"/>, and required only when <paramref name="keyed"/> (a webhook's). A root held by holder is read in
    /// two: found reaching every holder, its keys never opened there, then read again and opened holding only its row's holder,
    /// bound as it was found or no connection. Null when there's none; a throw when it can't be read now.
    /// </summary>
    public static async Task<Connected?> ConnectAsync(this InboundSource source, IServiceProvider services, Dispatcher dispatcher, string connection, InboundRoot? root, bool accepting, bool keyed,
        CancellationToken ct)
    {
        if (source.Options.Connect is { } connect)
        {
            return await connect(services, connection, ct) is { } found ? new Connected(found.Caller, found.Binding, found.Material, Owned: false) : null;
        }
        // Its key, as the seal and the namespace are bound to it: any other spelling of the route is no connection.
        if (root is null || !Guid.TryParseExact(connection, "D", out var key))
        {
            return null;
        }
        var (held, read) = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true), Reader, "a vendor's connection", async (unit, token) =>
            await source.Roots(unit, root).HeldAsync(source.Name, root, fresh: false, token)
                ? (true, null)
                : (false, await source.Roots(unit, root).ReadAsync(source.Name, root, key, accepting, keyed, locking: false, token)), ct);
        if (held)
        {
            read = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { EveryHolder = true }, Reader, "a vendor's connection", (unit, token) =>
                source.Roots(unit, root).ReadAsync(source.Name, root, key, accepting: false, keyed, locking: false, token), ct);
            if (accepting && read is { Binding: var found })
            {
                var opening = found.Holder is { } holder ? new WorkScope(found.Scope!, ReadOnly: true) { Holder = holder } : new WorkScope(null, ReadOnly: true);
                // Moved, reassigned or given a holder since it was found: not the connection that was, and nothing of it opened.
                read = await dispatcher.InUnitAsync(opening, Reader, "a vendor's connection", (unit, token) =>
                    source.Roots(unit, root).ReadAsync(source.Name, root, key, accepting: true, keyed, locking: false, token, expected: found), ct);
            }
        }
        return read is null ? null : read with { Root = root, Key = key };
    }

    /// <summary>
    /// The connection a kept delivery was accepted for, read as it's processed: from settings, or the row of the root its kept
    /// namespace begins with, so a Guid two roots' tables hold is never read from the other; found reaching every holder where
    /// <paramref name="kept"/> binds one, as it was accepted. A namespace no root here begins with (a Host whose configuration
    /// hasn't the root yet) is unrooted, so its attempt is left for one that has.
    /// </summary>
    public static async Task<(Connected? Connected, bool Unrooted)> ConnectKeptAsync(this InboundSource source, IServiceProvider services, Dispatcher dispatcher, string connection, InboundBinding kept,
        bool keyed, CancellationToken ct)
    {
        if (source.Options.Connect is not null)
        {
            return (await source.ConnectAsync(services, dispatcher, connection, null, accepting: false, keyed, ct), false);
        }
        if (!Guid.TryParseExact(connection, "D", out var key))
        {
            return (null, false);
        }
        return await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { EveryHolder = kept.Holder is not null }, Reader, "a vendor's connection", async (unit, token) =>
        {
            foreach (var root in source.Options.Roots)
            {
                if (kept.Namespace.StartsWith($"{await source.Roots(unit, root).RowAsync(source.Name, root, token)}/{key:D}@", StringComparison.Ordinal))
                {
                    return (await source.Roots(unit, root).ReadAsync(source.Name, root, key, accepting: false, keyed, locking: false, token) is { } read ? read with { Root = root, Key = key } : null,
                        false);
                }
            }
            return ((Connected?)null, true);
        }, ct);
    }

    private static IInboundRoots Roots(this InboundSource source, IServiceProvider unit, InboundRoot root) =>
        unit.GetService<IInboundRoots>() ?? throw new InvalidOperationException(InboxChecks.RootUnstored.Format(source.Name, root.Type.Name));
}
