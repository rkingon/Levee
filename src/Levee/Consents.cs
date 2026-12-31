namespace Levee;

/// <summary>
/// The third-party clients a person signed in has let act for them (Levee.Identity's consents): each held to one of their
/// partitions and the access words they consented to. Listed and revoked by the person's own operations, unscoped; a revoked
/// consent's tokens are refused at once, its refresh tokens with them.
/// </summary>
[Brief("Third-party apps (an MCP connector) acting for a member, with their consent",
    Shape = HostComposition.Head + "o.ThirdPartyClients())); MapMcp(...).LeveeResource(\"<YourName>\", \"<your.access>\"); [SignedIn(Caller.Delegate)] record (string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal; IConsents.MineAsync(), RevokeAsync(id).",
    Index = "`o.ThirdPartyClients()`, `.LeveeResource(...)`, `IConsents`",
    Doc = "docs/sign-in.md#Third-party clients")]
public interface IConsents
{
    /// <summary>The calling person's consents, newest first. From their unscoped read, never a [Cached] one.</summary>
    Task<IReadOnlyList<Consent>> MineAsync(CancellationToken ct);

    /// <summary>
    /// Revokes the calling person's consent <paramref name="id"/>, and every token issued under it, at once: false when they hold
    /// no such consent. From their unscoped write; it's the identity store's, so it holds whether or not the write commits.
    /// </summary>
    Task<bool> RevokeAsync(Guid id, CancellationToken ct);
}

/// <summary>A consent as it's listed.</summary>
/// <param name="Id">The consent's id, which revokes it.</param>
/// <param name="Client">The client's id: its metadata document's URL, or the one registration issued it.</param>
/// <param name="ClientName">The name the client gave itself.</param>
/// <param name="Scope">The scope key it acts at: a partition, or one of its sub-scopes where the app offers them (<c>acme:live</c>); empty for a staff connection, and for one at a whole parent (<see cref="Parent"/>).</param>
/// <param name="Resource">The resource its tokens are for.</param>
/// <param name="Access">The access words consented to.</param>
/// <param name="GrantedAt">When the person consented.</param>
public sealed record Consent(Guid Id, string Client, string ClientName, string Scope, string Resource, IReadOnlyList<string> Access, DateTimeOffset GrantedAt)
{
    /// <summary>A connection the person made as the platform's staff, in no partition (<see cref="Scope"/> is empty), under their staff grant.</summary>
    public bool Staff { get; init; }

    /// <summary>
    /// The parent (an organization) a connection acts across, every partition under it and its own level, where the member
    /// consented to it as a whole (<c>t.ParentConnections()</c>); null for any other, whose <see cref="Scope"/> says where it acts.
    /// </summary>
    public string? Parent { get; init; }
}

/// <summary>Consents where the process doesn't serve sign-in's third-party clients: every call refused with where they're served.</summary>
internal sealed class UnservedConsents(CurrentOperation current) : IConsents
{
    // A credential's call is refused as where consents are served, before the process is told it serves none.
    private InvalidOperationException Refused(string what)
    {
        if (current.Context is { } context)
        {
            ConsentChecks.Person(context, what);
        }
        return new(ConsentChecks.Unserved.Format(current.Context?.Descriptor.Name ?? "An operation", what));
    }

    public Task<IReadOnlyList<Consent>> MineAsync(CancellationToken ct) => throw Refused("list its consents");

    public Task<bool> RevokeAsync(Guid id, CancellationToken ct) => throw Refused("revoke a consent");
}

internal static class ConsentChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck Unserved = new(Area,
        "{0} asked IConsents to {1} in a process that doesn't serve third-party clients: a person's consents are the identity provider's, "
        + "read where the Host activates Levee.Identity's Host side. Fix: serve the operation from the Host that calls "
        + HostComposition.SignInWith("o.ThirdPartyClients()") + ", referencing Levee.Identity.Host, never from a worker.");

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "IConsents was asked to {0} outside an operation's handler, where no caller is known. "
        + "Fix: ask it from the handler of the person's own unscoped operation, awaited before it returns.");

    public static readonly RunTimeCheck NotAPerson = new(Area,
        "{0} asked IConsents to {1} as {2}, which isn't a person signed in: a delegate, a key or a client manages no consents. "
        + "Fix: send it as the member the Host made from a person's own token, [Operation(..., Unscoped = true)].");

    public static readonly RunTimeCheck Scoped = new(Area,
        "{0} asked IConsents to {1} from a scope: a person's consents are theirs across every partition. "
        + "Fix: declare the operation [Operation(..., Unscoped = true)], with no scope key.");

    public static readonly RunTimeCheck Cached = new(Area,
        "{0} lists IConsents from a [Cached] read, and a consent revoked on the sign-in pages moves no generation of the app's, so a kept answer would outlive it. "
        + "Fix: take [Cached] off the read.");

    public static readonly RunTimeCheck ConsentHeld = new(Area,
        "{0} asked IConsents to revoke consent {1}, and a call in flight spending under the staff connection it consents to holds it until its "
        + "write commits, longer than a revocation from inside a call waits (5 seconds, none from a call another call's handler sent, since what it "
        + "waits on may be waiting on it): nothing was revoked. Fix: revoke it from a call of its own, not sent from inside another, or send it again "
        + "once the call holding it has returned.");

    public static readonly RunTimeCheck FromRead = new(Area,
        "{0} revokes a consent and declares no write. Fix: revoke from the person's write, [Operation(..., Effects = Effects.Write, Unscoped = true)].");

    /// <summary>The handler's caller, a person's own, in no scope; refused otherwise.</summary>
    public static OperationContext Caller(OperationContext? running, string what, bool write)
    {
        var context = Person(running ?? throw new InvalidOperationException(ConsentChecks.OutsideHandler.Format(what)), what);
        var name = context.Descriptor.Name;
        if (!context.Scope.Unscoped || context.Scope.Key is not null)
        {
            throw new InvalidOperationException(ConsentChecks.Scoped.Format(name, what));
        }
        if (!write && context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(ConsentChecks.Cached.Format(name));
        }
        if (write && !context.DeclaresWrite)
        {
            throw new InvalidOperationException(ConsentChecks.FromRead.Format(name));
        }
        return context;
    }

    /// <summary>The handler's caller, a person signed in; a delegate's, a key's or a client's call refused whole.</summary>
    public static OperationContext Person(OperationContext context, string what)
    {
        // The caller's, not the app's mistake: the same operation lists a person's own. Refused for the whole call, whatever its
        // handler makes of the exception.
        if (context.Principal is not IMemberPrincipal || CredentialLimits.Of(context.Principal) is not null)
        {
            throw new OperationFailedException(context.Refuse(Error.Forbidden(LeveeErrors.AccessNotGranted,
                ConsentChecks.NotAPerson.Format(context.Descriptor.Name, what, context.Principal.GetType().Name))));
        }
        return context;
    }
}
