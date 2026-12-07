// fires: LEVEE131
// role: Contracts
using Levee;

namespace Examples.Wrong.Levee131;

// begin-snippet: levee131-wrong
// Names its organization, but runs in no one's scope: nothing pins the caller's membership of the organization it names.
[Operation("organizations.members", "member", Summary = "The organization's members.", Unscoped = true)]
public sealed record OrganizationMembers(string Organization) : IOperation<IReadOnlyList<string>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
// end-snippet
