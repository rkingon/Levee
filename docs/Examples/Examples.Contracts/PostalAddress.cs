using Levee;

namespace Examples.Contracts;

// begin-snippet: shared-record
[SharedRecord]
public sealed record PostalAddress(string Line1, string? Line2, string City, string Region, string PostalCode);
// end-snippet
