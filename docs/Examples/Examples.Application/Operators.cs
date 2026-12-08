using Levee;

namespace Examples.Application;

/// <summary>Whether a subject is one of the platform's own operators, as the operators table says.</summary>
[Port]
public interface IOperatorAccounts
{
    Task<bool> HoldsAsync(string subject, CancellationToken ct);
}

// begin-snippet: operator-admission
// An operator's credential says what they are; the operators table, which the Tool seeds first and operations add to
// after, says whether they still are. Checked in the operation's transaction, before its handler runs, and once per
// listing: an operator it would refuse every call is shown none of them.
[Refuses("access.not_an_operator")]
internal sealed class OperatorAdmission(IOperatorAccounts operators) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        await RefusedAsync(context.Principal, ct)
            ? Error.Forbidden("access.not_an_operator", "This operator isn't one of the platform's.")
            : null;

    public async ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context,
        CancellationToken ct) =>
        await RefusedAsync(context.Principal, ct) ? [] : operations;

    private async Task<bool> RefusedAsync(Principal principal, CancellationToken ct) =>
        principal.Kind == SubjectKind.Operator && !await operators.HoldsAsync(principal.Subject, ct);
}
// end-snippet
