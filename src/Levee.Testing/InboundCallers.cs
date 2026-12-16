namespace Levee.Testing;

/// <summary>
/// The callers a webhook's delivery runs as, which in production Levee alone makes from the connection a route names: for a
/// test that sends a delivery's operation through the dispatcher as its connection would, so what it declares is asserted
/// on the send (LEVEE127) and the access policy's grant to the connection is what admits it.
/// </summary>
public static class InboundCallers
{
    /// <summary>
    /// A delivery to a connection a scope owns, as <paramref name="source"/>'s route resolves it: in that scope. Its
    /// <paramref name="table"/> is the root's table as the database names it, schema first (<c>public.tenant_connections</c>),
    /// never the entity's name: with the source and the key it's the caller's subject, as Levee makes it.
    /// </summary>
    /// <param name="source">The inbound source, as it's registered.</param>
    /// <param name="table">The root's table, <c>schema.table</c> as the database names it (<c>public.tenant_connections</c>).</param>
    /// <param name="connection">The root's key, as the route names it.</param>
    /// <param name="scope">The scope the root is in.</param>
    public static ConnectionInScope InScope(string source, string table, Guid connection, string scope) => new(source, table, connection, scope);

    /// <summary>
    /// A delivery to a connection whose row is held by <paramref name="holder"/> in its scope (<c>EnableScopeHolderIsolation</c>):
    /// in that scope, as that holder. Its <paramref name="table"/> is the root's table as <see cref="InScope(string, string, Guid, string)"/>'s is.
    /// </summary>
    /// <param name="source">The inbound source, as it's registered.</param>
    /// <param name="table">The root's table, <c>schema.table</c> as the database names it (<c>public.agent_connections</c>).</param>
    /// <param name="connection">The root's key, as the route names it.</param>
    /// <param name="scope">The scope the root is in.</param>
    /// <param name="holder">The holder its row is held by (<c>agent:42</c>).</param>
    public static ConnectionInScope InScope(string source, string table, Guid connection, string scope, string holder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        return new(source, table, connection, scope, holder);
    }

    /// <summary>
    /// A delivery to a connection a parent owns (an organization's): its writes run in partitions under that parent. Its
    /// <paramref name="table"/> is the root's table as <see cref="InScope(string, string, Guid, string)"/>'s is.
    /// </summary>
    /// <param name="source">The inbound source, as it's registered.</param>
    /// <param name="table">The root's table, <c>schema.table</c> as the database names it (<c>public.text_lines</c>).</param>
    /// <param name="connection">The root's key, as the route names it.</param>
    /// <param name="parent">The parent the root is under.</param>
    public static ConnectionUnderParent UnderParent(string source, string table, Guid connection, string parent) => new(source, table, connection, parent);
}
