namespace Levee.Testing;

/// <summary>
/// The callers a webhook's delivery runs as, which in production Levee alone makes from the connection a route names: for a
/// test that sends a delivery's operation through the dispatcher as its connection would, so what it declares is asserted
/// on the send (LEVEE127) and the access policy's grant to the connection is what admits it.
/// </summary>
public static class InboundCallers
{
    /// <summary>A delivery to a connection a scope owns, as <paramref name="source"/>'s route resolves it: in that scope.</summary>
    /// <param name="source">The inbound source, as it's registered.</param>
    /// <param name="table">The connection's root table, <c>schema.table</c>.</param>
    /// <param name="connection">The root's key, as the route names it.</param>
    /// <param name="scope">The scope the root is in.</param>
    public static ConnectionInScope InScope(string source, string table, Guid connection, string scope) => new(source, table, connection, scope);

    /// <summary>A delivery to a connection a parent owns (an organization's): its writes run in partitions under that parent.</summary>
    /// <param name="source">The inbound source, as it's registered.</param>
    /// <param name="table">The connection's root table, <c>schema.table</c>.</param>
    /// <param name="connection">The root's key, as the route names it.</param>
    /// <param name="parent">The parent the root is under.</param>
    public static ConnectionUnderParent UnderParent(string source, string table, Guid connection, string parent) => new(source, table, connection, parent);
}
