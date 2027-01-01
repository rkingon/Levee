using Levee;

namespace Examples.Contracts;

// begin-snippet: own-account-contract
// A person's own account, in an app with no organizations: a tenant of one, its key their subject, opened as them after their
// first sign-in, before anything reads it. Each operation on the account's data is an IScopedOperation of the same key.
[Operation("accounts.open", "account", Summary = "Opens the caller's own account.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
public sealed record OpenAccount(string Account) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}
// end-snippet
