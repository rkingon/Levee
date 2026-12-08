using Levee;

namespace Examples.Contracts;

// begin-snippet: consent-contract
// The consent's start, as the member asks: the connection made (or its attempt begun again) before the vendor is ever asked.
[Operation("drive.connect", "member", Summary = "Starts connecting the member's Acme Drive: the attempt the authorization request carries.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["drive.unknown_connection"])]
public sealed record ConnectDrive(Guid Connection, string Tenant, Guid Attempt) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The callback's: the code the vendor sent the member back with, and PKCE's verifier, taken once, never answered back or audited.
[Operation("drive.consent", "member", Summary = "Finishes connecting the member's Acme Drive with the code it sent them back with.",
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Errors = ["drive.unknown_attempt"])]
public sealed record ConsentDrive(Guid Connection, string Tenant, Guid Attempt, [property: Secret] string Code, [property: Secret] string Verifier)
    : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

[Operation("drive.disconnect", "member", Summary = "Disconnects the member's Acme Drive.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Errors = ["drive.unknown_connection"])]
public sealed record DisconnectDrive(Guid Connection, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("drive.files", "member", Summary = "How many files the member's Acme Drive holds.", Errors = ["drive.unknown_connection"])]
public sealed record CountDriveFiles(Guid Connection, string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
