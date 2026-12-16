using Levee;

namespace Examples.Contracts;

// begin-snippet: consent-contract
// The consent's start, as the member asks: Levee's authorization request for their connection, and a repeat begins anew.
[Operation("drive.connect", "member", Summary = "Starts connecting the member's Acme Drive: where their browser goes to consent.",
    Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["drive.unknown_connection"])]
public sealed record ConnectDrive(Guid Connection, string Tenant) : IOperation<OAuthConsentRequest>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The callback's: what the vendor sent the member back with, as the web's mapping checked it, in the scope it was begun in.
[Operation("drive.consent", "member", Summary = "Finishes connecting the member's Acme Drive with the code it sent them back with.",
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record ConsentDrive(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Callback.Scope;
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
