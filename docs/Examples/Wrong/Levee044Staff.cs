// fires: LEVEE044
// role: Host
using Levee;

namespace Examples.Wrong.Levee044Staff;

// begin-snippet: levee044-staff-wrong
// Staff signed in as members: held to memberships they don't have, and what they do recorded as a customer's.
[SignedIn(Caller.Staff)]
public sealed record Staff(string Subject) : Principal(Subject), IMemberPrincipal;
// end-snippet
