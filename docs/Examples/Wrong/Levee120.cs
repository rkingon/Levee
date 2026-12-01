// fires: LEVEE120
// role: Adapter
using Levee;

namespace Examples.Wrong.Levee120;

// begin-snippet: levee120-wrong
[Settings("Acme")]
internal sealed record AcmeSettings(Uri Url, [property: Secret] string Key);
// end-snippet
