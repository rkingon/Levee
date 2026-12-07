using Levee;

namespace Examples.Contracts;

// begin-snippet: sign-in-operations
// A sign-in code's delivery: the app's own, sent by Levee as the system: the address personal, the code a secret the
// audit never keeps, the send id made where sign-in composes.
[Operation("sign_in.send_email_code", "sign-in", Summary = "Emails a one-time sign-in code.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendSignInEmail([property: Personal] string To, [property: Secret] string Code, DateTimeOffset Expires, [property: Personal] string SendId)
    : IOperation<Unit>;

// A guest's work kept: sent once, in the guest's own partition, as it becomes a member.
[Operation("sign_in.keep_guest_work", "sign-in", Summary = "Moves what a guest made to the member it became.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepGuestWork(string Partition, string Member) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}
// end-snippet

// begin-snippet: sign-in-decision
// Who signs into which web, as what: asked by Levee as the system as someone signs into a client, and again for every token
// it issues, so what it reads is read each time, never kept.
[Operation("sign_in.decide", "sign-in", Summary = "Decides who signs into which web, and as what.", Internal = true, Unscoped = true)]
public sealed record DecideSignIn(string Subject, string Client, bool Guest, bool ThirdParty) : IOperation<SignInAs>;
// end-snippet
