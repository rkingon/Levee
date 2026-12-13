using System.Globalization;
using Levee;

namespace Examples.Domain;

// begin-snippet: sign-on-domain-root
// A domain a tenant claims for its provider, and verifies by publishing the claim's proof in the domain's DNS. Many tenants
// may claim one domain; one verifies it, which routes its addresses to that tenant's provider and has it vouch for them.
public sealed class SignOnDomain : IAggregateRoot
{
    private SignOnDomain(Guid id, string tenant, Guid provider, string name)
    {
        Id = id;
        Tenant = tenant;
        Provider = provider;
        Name = name;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public Guid Provider { get; private set; }

    public string Name { get; private set; }

    public bool Verified { get; private set; }

    public uint Version { get; private set; }

    // The claim's own, so one tenant's published proof verifies no other tenant's claim.
    public string Proof => $"sign-on-verification={Id}";

    public static SignOnDomain Claim(Guid id, string tenant, Guid provider, string name) => new(id, tenant, provider, name);

    /// <summary>
    /// A domain as it's kept, claimed, routed and vouched for: its ASCII form (IDNA), lower case, no trailing dot, so one
    /// domain is one key to the index however it's spelled; null for what isn't a domain name.
    /// </summary>
    public static string? Canonical(string domain)
    {
        try
        {
            // ASCII first: a Unicode full stop (。) ends a domain as a dot does, once it's mapped.
            var name = new IdnMapping().GetAscii(domain.Trim()).ToLowerInvariant().TrimEnd('.');
            return name.Contains('.', StringComparison.Ordinal) && Uri.CheckHostName(name) == UriHostNameType.Dns ? name : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public void Verify() => Verified = true;
}
// end-snippet
