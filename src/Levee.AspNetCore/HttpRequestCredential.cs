namespace Levee.AspNetCore;

/// <summary>The HTTP request a projection without HTTP of its own (MCP) answers, as Levee selected its credential.</summary>
internal sealed class HttpRequestCredential : IRequestCredential
{
    public Task<EvidenceSelection?> SelectAsync(IServiceProvider services, bool carriesUser) => CredentialMappings.ForProjectionAsync(services, carriesUser);
}
