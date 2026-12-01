// fires: LEVEE121
// role: Application
using Levee;

namespace Examples.Wrong.Levee121;

public sealed record MemberView(string Id, [property: Personal] string Email);

// begin-snippet: levee121-wrong
// Kept as long as the store's default says, in plain text, whoever reads the key.
internal sealed record MemberOf(string Id) : ICacheKey<MemberView>;
// end-snippet
