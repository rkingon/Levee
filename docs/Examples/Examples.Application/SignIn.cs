using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: sign-in-handlers
internal sealed class SendSignInEmailHandler(IMailer mailer) : IOperationHandler<SendSignInEmail, Unit>
{
    // Sent inline: a person is waiting at the page.
    public Task<Result<Unit>> HandleAsync(SendSignInEmail operation, OperationContext context, CancellationToken ct) =>
        mailer.SendAsync(new Mail("platform", "Your sign-in code", $"Your code is {operation.Code}. It works once, for ten minutes.", operation.To),
            operation.SendId, ct);
}

internal sealed class KeepGuestWorkHandler(IMemberships memberships) : IOperationHandler<KeepGuestWork, Unit>
{
    // What the guest made stays in its partition, which becomes the member's: its owner, in the same write.
    public async Task<Result<Unit>> HandleAsync(KeepGuestWork operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Member, "owner", ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: sign-in-decision-handler
internal sealed class DecideSignInHandler(IOperatorAccounts operators) : IOperationHandler<DecideSignIn, SignInAs>
{
    // Admin is the platform's operators' alone, the portal its members' and guests', and a connector a member consents to
    // acts for them as a member. The operators table is read at every token, so taking someone off it ends their Admin session
    // at its next refresh.
    public async Task<Result<SignInAs>> HandleAsync(DecideSignIn operation, OperationContext context, CancellationToken ct) =>
        (operation.Client, operation.Guest, await operators.HoldsAsync(operation.Subject, ct)) switch
        {
            (_, false, _) when operation.ThirdParty => SignInAs.Person,
            ("admin", false, true) => SignInAs.Staff,
            ("portal", false, false) => SignInAs.Person,
            ("portal", true, _) => SignInAs.Guest,
            _ => SignInAs.Refused,
        };
}
// end-snippet
