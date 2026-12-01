using System.ComponentModel;
using Levee;

// begin-snippet: vocabulary
// The data dictionary: each field described once, by its wire name, wherever a contract carries it.
[assembly: Vocabulary(typeof(Examples.Contracts.Terms))]

namespace Examples.Contracts;

public static class Terms
{
    [Description("The tenant's key, as its members sign in under it.")]
    public const string Tenant = "tenant";

    [Description("A note's text, as its writer wrote it.")]
    public const string Text = "text";
}
// end-snippet
