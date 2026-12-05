using Levee;

namespace Examples.Domain;

// begin-snippet: credential-record
// What a tenant's Acme account is, as Acme issued it: text alone, its key a secret the build leaves out of how it prints.
[Credential]
public sealed partial record AcmeAccount(string Account, [property: Secret] string Key);
// end-snippet
