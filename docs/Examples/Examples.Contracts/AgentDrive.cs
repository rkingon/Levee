using Levee;

namespace Examples.Contracts;

// begin-snippet: agent-consent-contract
// An owner connects one of the tenant's agents to Acme Drive by their own consent, for the agent, which has no browser: both
// steps consent for the agent the input names (Holders = Holders.Consent), under one access word, and the owner's call holds
// no agent of its own.
[Operation("agents.drive_connect", "owner", Summary = "Starts connecting an agent's Acme Drive by the owner's own consent: where their browser goes.",
    Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent, Errors = ["agents.unknown_drive"])]
public sealed record ConnectAgentDrive(string Tenant, Guid Agent, Guid Connection) : IOperation<OAuthConsentRequest>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => $"agent:{Agent}";
}

// The callback's: the scope and the agent it was begun for, as the mapping checked them.
[Operation("agents.drive_consent", "owner", Summary = "Finishes connecting an agent's Acme Drive, once the account it reached is the one it had.",
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Holders = Holders.Consent,
    Errors = ["agents.unknown_drive", "agents.drive_other_account"])]
public sealed record ConsentAgentDrive(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Callback.Scope;

    string? IHeldOperation.HolderKey => Callback.Holder;
}
// end-snippet
