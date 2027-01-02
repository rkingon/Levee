using Levee.Identity;

namespace Levee.IntegrationTests;

/// <summary>A person's own write ending their account, and nothing after it: its finisher is left for the test, or the sweep, to run.</summary>
[Operation("identity.end_my_account", "signed-in", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EndMyAccount : IOperation<Unit>;

internal sealed class EndMyAccountHandler(PostgresAccountEndings endings) : IOperationHandler<EndMyAccount, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EndMyAccount operation, OperationContext context, CancellationToken ct)
    {
        await endings.EndAsync(context.Principal.Subject, ct);
        return Unit.Value;
    }
}
