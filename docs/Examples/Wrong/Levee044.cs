// fires: LEVEE044
// role: Host
using Levee;

namespace Examples.Wrong.Levee044;

// begin-snippet: levee044-wrong
// A person whose tenant the token carries: one tenant forever, and the database can't hold them to it.
[SignedIn(Caller.Person)]
public sealed record Member(string Subject, string Tenant) : Principal(Subject);
// end-snippet
