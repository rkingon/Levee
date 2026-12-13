using Levee;

namespace Sample.Adapters;

/// <summary>
/// The prefixes of the credentials the Sample hands out, which a Host that issues or reads them declares and the owner writes
/// into its database (LeveeSchema.CredentialLeads); apart from the Sample's tables, so a Host that hands out none declares none.
/// </summary>
public static class SampleCredentials
{
    public static CredentialLeads Leads { get; } = new CredentialLeads
    {
        RegisteredClients = new("sample_"),
        ThirdPartyClients = new("samplec_"),
        ApiKeys = new("samplek_"),
    };
}
