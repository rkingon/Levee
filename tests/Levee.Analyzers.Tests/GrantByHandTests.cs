using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE150 and LEVEE151: a user's refresh token and authorization code are exchanged by Levee, never by a form of the app's.</summary>
public sealed class GrantByHandTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);

    private static async Task<IReadOnlyList<(string Id, string Message)>> CompileAsync(string form, string made) =>
        [.. (await Probe.CompileAsync("Adapter", $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;

            {{form}}

            [Provider("acme_auth", Naming = System.Text.Json.Serialization.JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Sandbox)]
            public sealed class AcmeAuth(ProviderClient<AcmeAuth> auth)
            {
                private const string Refresh = "refresh_token";

                [ProviderAction("token", Acts.Reads)]
                public Task<Result<Unit>> TokenAsync(string value, CancellationToken ct) => auth.SendAsync<Unit>(ProviderRequest.PostForm("oauth/token", {{made}}), ct);

                [ProviderAction("token.named", Acts.Reads)]
                public Task<Result<Unit>> NamedAsync(string value, CancellationToken ct) => auth.SendAsync<Unit>(ProviderRequest.PostForm(form: {{made}}, path: "oauth/token"), ct);
            }
            """, "App", [Levee, Http])).Errors.Where(d => d.Id is "LEVEE150" or "LEVEE151").Select(d => (d.Id, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))];

    [Theory]
    [InlineData("public sealed record Grant(string GrantType, string RefreshToken);", "new Grant(\"refresh_token\", value)", "LEVEE150")]
    [InlineData("public sealed record Grant(string GrantType, string RefreshToken);", "new Grant(Refresh, value)", "LEVEE150")]
    [InlineData("public sealed record Grant(string RefreshToken) { public string? GrantType { get; init; } }", "new Grant(value) { GrantType = \"refresh_token\" }", "LEVEE150")]
    [InlineData("public sealed record Grant([property: System.Text.Json.Serialization.JsonPropertyName(\"grant_type\")] string Kind, string Code);", "new Grant(\"authorization_code\", value)", "LEVEE151")]
    [InlineData("public sealed record Grant(string grant_type, string code);", "new Grant(\"authorization_code\", value)", "LEVEE151")]
    public async Task A_grant_levee_makes_sent_by_a_form_of_the_apps_is_refused(string form, string made, string rule)
    {
        var raised = await CompileAsync(form, made);

        // Once as written, once with its arguments named out of order.
        Assert.Equal([rule, rule], raised.Select(r => r.Id));
        Assert.Contains(raised, r => r.Message.StartsWith("AcmeAuth.TokenAsync sends OAuth's", StringComparison.Ordinal));
        Assert.Contains(raised, r => r.Message.StartsWith("AcmeAuth.NamedAsync sends OAuth's", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public sealed record Grant(string GrantType, string Assertion);", "new Grant(\"urn:ietf:params:oauth:grant-type:jwt-bearer\", value)")]
    [InlineData("public sealed record Grant(string GrantType, string Scope);", "new Grant(\"client_credentials\", value)")]
    [InlineData("public sealed record Grant(string GrantType, string RefreshToken);", "new Grant(value, value)")]
    [InlineData("public sealed record Grant(string Kind, string RefreshToken);", "new Grant(\"refresh_token\", value)")]
    public async Task A_grant_levee_doesnt_make_or_one_it_cant_read_is_the_apps(string form, string made) =>
        Assert.Empty(await CompileAsync(form, made));
}
