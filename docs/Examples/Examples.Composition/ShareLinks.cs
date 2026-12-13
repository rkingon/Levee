using Levee;

namespace Examples.Composition;

// begin-snippet: share-link-principal
// Who a share link is: the link to one note, in its note's tenant, recorded as the link; no member, so its token opens what
// the policy grants a link and nothing else.
internal sealed record NoteLink(string Tenant, Guid Note) : Principal($"link/{Note}"), IScopedPrincipal
{
    string IScopedPrincipal.ScopeKey => Tenant;
}
// end-snippet
