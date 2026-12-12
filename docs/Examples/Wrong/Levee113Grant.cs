// fires: LEVEE113
// role: Application
using Levee;

namespace Examples.Wrong.Levee113Grant;

// begin-snippet: levee113-grant-wrong
internal sealed class SingleSignOnGrants : IAccessGrants
{
    public IReadOnlyCollection<string> Words => ["sso"];

    // The module's system, in whatever tenant the input names
    public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is SystemPrincipal { Subject: "examples.sso" });
}
// end-snippet
