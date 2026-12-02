using Levee;

// begin-snippet: vocabulary
// Every member of this project's contract written as tenant or importedFrom is described by its term, in catalog.json and
// every schema, with no [Description] of its own.
[assembly: Vocabulary(typeof(Examples.Contracts.Terms))]

namespace Examples.Contracts;

public static class Terms
{
    public const string Tenant = "The tenant's key: whose rows the call reads and writes.";

    public const string ImportedFrom = "Where the notes came from, as the caller names it.";
}
// end-snippet
