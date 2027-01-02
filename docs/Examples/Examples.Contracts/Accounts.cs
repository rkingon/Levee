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

// begin-snippet: own-account-close-contract
// A person's own account closed, by its owner: its write ends the partition, holding it from every other write as it opens.
[Operation("accounts.close", "owner", Summary = "Closes the caller's own account.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseAccount(string Account) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}
// end-snippet

// begin-snippet: own-account-delete-contract
// A person deleting their account, and the tenant of one that's theirs with it, in one write: it holds the tenant as it opens,
// and it's External, since it removes their saved cards at the payment vendor before anything ends.
[Operation("accounts.delete", "owner", Summary = "Deletes the caller's account and the tenant that's theirs.", Effects = Effects.Write | Effects.External,
    Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record DeleteAccount(string Account) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}
// end-snippet
