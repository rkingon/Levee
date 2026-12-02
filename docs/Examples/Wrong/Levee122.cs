// fires: LEVEE122
// role: Contracts
using System.ComponentModel;
using Levee;

[assembly: Vocabulary(typeof(Examples.Wrong.Levee122.Terms))]

namespace Examples.Wrong.Levee122;

public static class Terms
{
    public const string Tenant = "The tenant's key: whose rows the call reads and writes.";
}

// begin-snippet: levee122-wrong
// tenant means one thing across the contract; here it says another.
[Operation("notes.count", "member", Summary = "How many notes the tenant has.")]
public sealed record CountNotes([property: Description("The tenant to count.")] string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet
