using Microsoft.AspNetCore.Http;

namespace Levee.AspNetCore;

/// <summary>The current HTTP request's refusal, for MCP, which resolves its caller through the app's own delegate.</summary>
internal sealed class HttpRequestCredential(IHttpContextAccessor accessor) : IRequestCredential
{
    public async Task<bool> RefusedAsync() =>
        accessor.HttpContext is { } http && await LeveeEndpointRouteBuilderExtensions.CredentialRefusedAsync(http);

    public async Task<CredentialMapping> MappingAsync() =>
        accessor.HttpContext is { } http ? await CredentialMappings.DefaultAsync(http) : CredentialMapping.None;
}
