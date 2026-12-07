using Levee;

namespace Examples.Contracts;

// begin-snippet: partition-name-contract
// What a tenant is called where its member picks one (the consent page, Connected apps): sent by sign-in as the system, in
// the tenant it names, for each tenant the member belongs to.
[Operation("tenants.name", "sign-in", Summary = "What a tenant is called: its first team's name, as its founder named it.", Internal = true)]
public sealed record NameTenant(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: consents-contract
// The apps a person has let act for them, across every tenant: theirs to list and revoke, in no one's scope.
[Operation("consents.mine", "person", Summary = "The apps the caller has let act for them.", Unscoped = true)]
public sealed record MyConnectedApps : IOperation<IReadOnlyList<ConnectedAppView>>;

[Operation("consents.revoke", "person", Summary = "Revokes an app's access, and every token it holds, at once.", Unscoped = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeConnectedApp(Guid Id) : IOperation<bool>;

public sealed record ConnectedAppView(Guid Id, string Client, string Name, string Tenant, IReadOnlyList<string> Access, DateTimeOffset GrantedAt);
// end-snippet
