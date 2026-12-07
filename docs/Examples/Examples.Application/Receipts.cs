using Examples.Contracts;
using Levee;

namespace Examples.Application;

/// <summary>A shop's receipt printer, over its maker's SDK: a print is held to no key, and a print can be looked up by the reference it was sent with.</summary>
[Port]
public interface IReceiptPrinter
{
    Task<Result<Unit>> PrintAsync(string tenant, Guid order, [SendId] string reference, CancellationToken ct);

    /// <summary>Whether the printer printed under <paramref name="reference"/>: null when its log can't say yet.</summary>
    Task<Result<bool?>> PrintedAsync([SendId] string reference, CancellationToken ct);
}

// begin-snippet: effect-once
// The printer's SDK holds a print to no key: a marker of Levee's does. A run that finds it may have printed asks the
// printer's log, which the maker documents as complete, and prints again only where it says none.
internal sealed class PrintReceiptHandler(IExternalEffects effects, IReceiptPrinter printer) : IOperationHandler<PrintReceipt, Unit>
{
    public Task<Result<Unit>> HandleAsync(PrintReceipt operation, OperationContext context, CancellationToken ct) =>
        effects.OnceAsync("receipts.print", operation.SendId,
            c => printer.PrintAsync(operation.Tenant, operation.OrderId, operation.SendId, c),
            async c => (await printer.PrintedAsync(operation.SendId, c)).Map(printed => printed switch
            {
                true => Landing.Of(Unit.Value),
                false => Landing<Unit>.Absent,
                null => Landing<Unit>.Unknown,
            }), ct);
}
// end-snippet
