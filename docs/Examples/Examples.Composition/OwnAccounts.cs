using Levee;

namespace Examples.Composition;

// begin-snippet: own-account-policy
// The access policy of an app whose people each have an account and nothing else: a person is granted the account whose key
// is their subject, and no other, whoever its members are. Its one role: o.Membership(m => m.Role("owner", "owner", "member")).
// Levee.Identity's subjects hold no ':', which would divide the key; a provider's that may is escaped here as in the key.
[Refuses("access.denied")]
internal sealed class OwnAccountPolicy : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            ("account", Person p) when request.Scope.Key == p.Subject => null, // opening it: no membership is asked of a founding write, so this is all that holds it
            ("member" or "owner", Person p) when request.Scope.Key == p.Subject => null, // all they do in it, closing it too, where a second member is refused
            ("sign-in", SystemPrincipal { Subject: IdentitySender.Subject }) => null, // the codes sign-in sends
            (var access, AnonymousPrincipal) => Error.Unauthenticated($"'{access}' needs a caller who's signed in: sign in first."),
            var (access, _) => Error.Forbidden("access.denied", $"Nothing grants '{access}' here."),
        });
}
// end-snippet
