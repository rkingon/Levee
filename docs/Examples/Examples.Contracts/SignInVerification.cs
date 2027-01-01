using Levee;

namespace Examples.Contracts;

// begin-snippet: vendor-code-operations
// A code the vendor makes, sends and checks. The send answers the vendor's reference to it, which Levee keeps in place of a
// code; the check asks about that reference and what the person typed, a secret the audit never keeps. Levee sends both as the
// system, each Id its own act's: the send's, and each try's.
[Operation("sign_in.send_verification", "sign-in", Summary = "Has the vendor send a one-time sign-in code.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendSignInVerification(Guid Id, [property: Personal] string To) : IOperation<string>;

[Operation("sign_in.check_verification", "sign-in", Summary = "Asks the vendor whether a typed sign-in code is right.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record CheckSignInVerification(Guid Id, string Reference, [property: Secret] string Code) : IOperation<SignInCodeVerdict>;
// end-snippet
