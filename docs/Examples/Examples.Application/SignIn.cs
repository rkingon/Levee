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
