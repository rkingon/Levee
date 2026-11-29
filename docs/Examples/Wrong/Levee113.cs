// fires: LEVEE113
// role: Host
using Levee;

namespace Examples.Wrong.Levee113;

public sealed record Member(string Subject, string Tenant) : Principal(Subject);

// begin-snippet: levee113-wrong
[Refuses("access.denied")]
internal sealed class AccessPolicy : IAccessPolicy
{
    // Any member, in whatever tenant the input names
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is Member ? null : Error.Forbidden("access.denied", "Sign in."));
}
// end-snippet
