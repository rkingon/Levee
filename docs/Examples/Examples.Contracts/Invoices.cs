using Examples.Kernel;
using Levee;

namespace Examples.Contracts;

// begin-snippet: event-units
// A list's unit counts its items; a value object's is its type's, so the member says none.
[ProductEvent("Invoice Paid")]
public sealed record InvoicePaid(Cents Total, [property: Unit("day")] IReadOnlyList<int> DaysLate);
// end-snippet
