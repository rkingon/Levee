using Levee;

namespace Examples.Contracts;

// begin-snippet: caller-addresses-contract
// The caller's own phone and email, for their profile: in no one's scope, and never [Cached] (LEVEE162).
[Operation("profile.contact", "person", Summary = "The caller's verified phone number and email, for their profile.", Unscoped = true)]
public sealed record ProfileContact : IOperation<ProfileContactView>;

public sealed record ProfileContactView([property: Personal] string? Phone, [property: Personal] string? Email, bool EmailConfirmed);
// end-snippet

// begin-snippet: address-holder-contract
// Who holds an address confirmed, for the platform's own suppression: internal, and the platform's caller's alone.
[Operation("suppressions.holder", "platform-admin", Summary = "Who holds an email or phone number, for the platform's suppression list.",
    Platform = true, Internal = true)]
public sealed record AddressHolder([property: Personal] string Address) : IOperation<AddressHolderView>;

public sealed record AddressHolderView(string? Subject);
// end-snippet
