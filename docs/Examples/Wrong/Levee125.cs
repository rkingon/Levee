// fires: LEVEE125
// role: Domain
using Levee;

namespace Examples.Wrong.Levee125;

// begin-snippet: levee125-wrong
// A credential that prints its key, kept on a connection.
public sealed record AcmeAccount(string Account, string Key);

public sealed class AcmeConnection
{
    public Sealed<AcmeAccount>? Account { get; private set; }
}
// end-snippet
