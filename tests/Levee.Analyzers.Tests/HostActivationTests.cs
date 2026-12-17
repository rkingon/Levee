using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A module of Levee's own's Host side activated by the serving Host's references: the Host gets <c>AddLeveeHost</c> and
/// <c>MapLeveeHost</c> calling each side it references, with what it chooses; a Tool, and a Host referencing none, get nothing;
/// a Host calling a side's own <c>Add…</c>/<c>Map…</c>, or not calling its activation, fails the build (LEVEE196).
/// </summary>
public sealed class HostActivationTests
{
    private static readonly string AspNetCore = Path.GetDirectoryName(typeof(Microsoft.AspNetCore.Builder.WebApplication).Assembly.Location)!;

    private static readonly MetadataReference[] Web =
        [.. Directory.GetFiles(AspNetCore, "*.dll").Where(p => Path.GetFileName(p).StartsWith("Microsoft.", StringComparison.Ordinal)).Select(p => MetadataReference.CreateFromFile(p))];

    private static Task<Probe.Output> Compile(string role, string assembly, string code, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing Levee;\n" + code, assembly, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. Web, .. more]);

    /// <summary>Levee.Identity, Levee.ApiAccess and Levee.Inbound and their Host sides, by the names and entry points Levee's ship.</summary>
    private static readonly Lazy<Task<MetadataReference[]>> Packages = new(async () =>
    {
        async Task<MetadataReference> Package(string name, string code, params MetadataReference[] more)
        {
            var built = await Compile("", name, code, more);
            Assert.All(built.Errors, e => Assert.Equal("LEVEE001", e.Id));
            return built.Reference();
        }
        var identity = await Package("Levee.Identity", """
            [assembly: LeveeModule(typeof(Levee.Identity.IdentityModule), "identity")]
            namespace Levee.Identity { public sealed class IdentityModule : LeveeModule { } }
            """);
        var keys = await Package("Levee.ApiAccess", """
            [assembly: LeveeModule(typeof(Levee.ApiAccess.ApiAccessModule), "api_access")]
            namespace Levee.ApiAccess { public sealed class ApiAccessModule : LeveeModule { } }
            """);
        var inbound = await Package("Levee.Inbound", """
            [assembly: LeveeModule(typeof(Levee.Inbound.InboundModule), "inbound")]
            namespace Levee.Inbound { public sealed class InboundModule : LeveeModule { } }
            """);
        var identityHost = await Package("Levee.Identity.Host", """
            [assembly: LeveeModuleHost("identity")]
            namespace Levee.Identity
            {
                public sealed class LeveeIdentityOptions { public string Issuer { get; set; } = ""; public SignInMethods SignIn { get; } = new(); }
                public sealed class SignInMethods { public SignInMethods ExternalLogins() => this; public SignInMethods Passkeys() => this; }
                public static class LeveeIdentitySetup { public static void Migrate() { } }
            }
            namespace Microsoft.Extensions.DependencyInjection
            {
                public static class LeveeIdentityServiceCollectionExtensions
                {
                    public static Microsoft.AspNetCore.Authentication.AuthenticationBuilder AddLeveeIdentity(this IServiceCollection services,
                        Microsoft.Extensions.Configuration.IConfiguration configuration, Microsoft.Extensions.Hosting.IHostEnvironment environment,
                        Action<Levee.Identity.LeveeIdentityOptions>? configure = null) => new(services);
                }
            }
            namespace Levee.Identity
            {
                public static class LeveeIdentityEndpoints
                {
                    public static Microsoft.AspNetCore.Routing.IEndpointRouteBuilder MapLeveeIdentity(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints) => endpoints;
                }
            }
            """, identity);
        var keysHost = await Package("Levee.ApiAccess.Host", """
            [assembly: LeveeModuleHost("api_access")]
            namespace Levee.ApiAccess
            {
                public static class LeveeApiKeys
                {
                    public const string Scheme = "Levee.ApiKey";
                    public static Microsoft.AspNetCore.Authentication.AuthenticationBuilder AddLeveeApiKeys(this Microsoft.AspNetCore.Authentication.AuthenticationBuilder builder) => builder;
                }
            }
            """, keys);
        var inboundHost = await Package("Levee.Inbound.Host", """
            [assembly: LeveeModuleHost("inbound")]
            namespace Levee
            {
                public static class LeveeWebhookEndpointRouteBuilderExtensions
                {
                    public static Microsoft.AspNetCore.Builder.IEndpointConventionBuilder MapLeveeWebhook<TSource>(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string pattern)
                        where TSource : class => null!;
                    public static Microsoft.AspNetCore.Builder.IEndpointConventionBuilder MapLeveeWebhook<TSource>(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string pattern, string root)
                        where TSource : class => null!;
                }
            }
            """, inbound);
        return [identity, keys, inbound, identityHost, keysHost, inboundHost];
    });

    private static async Task<Probe.Output> HostAsync(string body)
    {
        var packages = await Packages.Value;
        var composition = await Compile("Composition", "Acme.Composition", "namespace Acme.Composition;\ninternal static class Nothing { }", packages[..3]);
        Assert.Empty(composition.Errors);
        return await Compile("Host", "Acme.Host", $$"""
            using Levee.Generated;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            namespace Acme.Host;
            public sealed class TextsSource { }
            public sealed class AcmeLoginOptions : Microsoft.AspNetCore.Authentication.RemoteAuthenticationOptions { }
            public static class AcmeLogin
            {
                public static Microsoft.AspNetCore.Authentication.AuthenticationBuilder AddAcme(this Microsoft.AspNetCore.Authentication.AuthenticationBuilder auth) => auth;
                public static Microsoft.AspNetCore.Authentication.AuthenticationBuilder AddAcme(this Microsoft.AspNetCore.Authentication.AuthenticationBuilder auth,
                    Action<AcmeLoginOptions> configure) => auth;
            }
            internal static class Program
            {
                public static void Serve(WebApplicationBuilder builder, WebApplication app)
                {
                    {{body}}
                }
            }
            """, [.. packages, composition.Reference()]);
    }

    private static IEnumerable<string> Messages(Probe.Output output, string id) =>
        output.Errors.Where(d => d.Id == id).Select(d => d.GetMessage(CultureInfo.InvariantCulture));

    [Fact]
    public async Task A_serving_Host_activates_and_maps_each_side_it_references_with_its_choices()
    {
        var host = await HostAsync("""
            builder.AddLeveeHost(o => o.Identity(i => i.Issuer = "https://example.com").ApiKeys().Webhook<TextsSource>("/webhooks/texts/{connection}"));
            app.MapLeveeHost();
            """);

        Assert.Empty(host.Errors);
        var generated = host.Generated("Levee.Host.g.cs");
        Assert.Contains("global::Microsoft.Extensions.DependencyInjection.LeveeIdentityServiceCollectionExtensions.AddLeveeIdentity(builder.Services, builder.Configuration, builder.Environment, options.IdentityOptions);",
            generated, StringComparison.Ordinal);
        Assert.Contains("global::Levee.ApiAccess.LeveeApiKeys.AddLeveeApiKeys(authentication);", generated, StringComparison.Ordinal);
        Assert.Contains("global::Levee.Identity.LeveeIdentityEndpoints.MapLeveeIdentity(app);", generated, StringComparison.Ordinal);
        Assert.Contains("global::Levee.LeveeWebhookEndpointRouteBuilderExtensions.MapLeveeWebhook<TSource>(endpoints, pattern, root);", generated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_that_doesnt_activate_or_map_them_fails_the_build()
    {
        var unactivated = await HostAsync("");
        var unmapped = await HostAsync("builder.AddLeveeHost();");

        Assert.Contains(Messages(unactivated, "LEVEE196"), m => m.Contains("Fix: builder.AddLeveeHost(o => o.<YourSide>(<YourChoices>))", StringComparison.Ordinal));
        Assert.Contains(Messages(unmapped, "LEVEE196"), m => m.Contains("Fix: app.MapLeveeHost()", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Host_calling_a_sides_own_activation_or_mapping_fails_the_build_with_where_its_choices_go()
    {
        var host = await HostAsync("""
            builder.AddLeveeHost();
            Microsoft.Extensions.DependencyInjection.LeveeIdentityServiceCollectionExtensions.AddLeveeIdentity(builder.Services, builder.Configuration, builder.Environment);
            app.MapLeveeHost();
            app.MapLeveeWebhook<TextsSource>("/webhooks/texts/{connection}");
            """);

        var refused = Messages(host, "LEVEE196").ToList();
        Assert.Contains(refused, m => m.Contains("calls AddLeveeIdentity itself", StringComparison.Ordinal) && m.Contains("host.Identity(o => <YourOptions>)", StringComparison.Ordinal));
        Assert.Contains(refused, m => m.Contains("calls MapLeveeWebhook itself", StringComparison.Ordinal) && m.Contains("o.Webhook<YourSource>", StringComparison.Ordinal));
    }

    /// <summary>A side's own activation, as 0.17 called it, is one cause: told once, by the Fix that names the generated call in its place.</summary>
    [Fact]
    public async Task A_side_activated_by_its_own_call_as_before_is_told_once()
    {
        var host = await HostAsync("""
            Levee.ApiAccess.LeveeApiKeys.AddLeveeApiKeys(builder.Services.AddAuthentication());
            """);

        var keys = Assert.Single(Messages(host, "LEVEE196"),
            m => m.Contains("Levee.ApiAccess.Host", StringComparison.Ordinal) || m.Contains("AddLeveeApiKeys", StringComparison.Ordinal));
        Assert.Contains("calls AddLeveeApiKeys itself", keys, StringComparison.Ordinal);
        Assert.Contains("builder.AddLeveeHost(o => o.ApiKeys())", keys, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("builder.AddLeveeHost(host => host.Identity(o => o.SignIn.Passkeys(), auth => auth.AddOAuth(\"acme\", a => { })));", "AddOAuth",
        "AddOAuth(\"acme\", <YourConfigureOptions>)")]
    [InlineData("builder.AddLeveeHost(host => host.Identity(o => { }, auth => auth.AddOAuth(\"acme\", \"Acme\", a => { })));", "AddOAuth",
        "AddOAuth(\"acme\", \"Acme\", <YourConfigureOptions>)")]
    [InlineData("builder.AddLeveeHost(host => host.Identity(o => { })); builder.Services.AddAuthentication().AddOAuth<Microsoft.AspNetCore.Authentication.OAuth.OAuthOptions, Microsoft.AspNetCore.Authentication.OAuth.OAuthHandler<Microsoft.AspNetCore.Authentication.OAuth.OAuthOptions>>(\"sso\", a => { });", "AddOAuth",
        "AddOAuth<OAuthOptions, OAuthHandler<OAuthOptions>>(\"sso\", <YourConfigureOptions>)")]
    public async Task A_Host_adding_an_external_scheme_without_external_logins_fails_the_build_with_the_call_moved_where_they_go(string body, string added, string moved)
    {
        var host = await HostAsync(body + "\napp.MapLeveeHost();");

        var message = Assert.Single(Messages(host, "LEVEE280"));
        Assert.StartsWith(added + " adds an external sign-in scheme", message, StringComparison.Ordinal);
        Assert.Contains($"Fix: declare them where the Host composes sign-in, builder.AddLeveeHost(host => host.Identity(o => o.SignIn.ExternalLogins(), auth => auth.{moved}))",
            message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The start offers a scheme by its display name alone (OfferedSchemes): one given none, or one only the running app knows,
    /// is never the build's; nor a helper of the app's or a vendor's taking a remote handler's options, which may add no scheme.
    /// </summary>
    [Theory]
    [InlineData("auth.AddAcme()")]
    [InlineData("auth.AddAcme(a => { })")]
    [InlineData("auth.AddOAuth(\"acme\", null, a => { })")]
    [InlineData("auth.AddOAuth(\"acme\", \"\", a => { })")]
    [InlineData("auth.AddOAuth(\"acme\", builder.Configuration[\"Acme:Name\"], a => { })")]
    public async Task A_scheme_the_start_wouldnt_offer_or_cant_be_told_by_the_build_builds(string added)
    {
        var host = await HostAsync($"builder.AddLeveeHost(host => host.Identity(o => o.SignIn.Passkeys(), auth => {added}));\napp.MapLeveeHost();");

        Assert.Empty(Messages(host, "LEVEE280"));
    }

    [Theory]
    [InlineData("builder.AddLeveeHost(host => host.Identity(o => o.SignIn.ExternalLogins(), auth => auth.AddOAuth(\"acme\", a => { })));")]
    [InlineData("builder.AddLeveeHost(host => host.Identity(o => o.SignIn.Passkeys().ExternalLogins())); builder.Services.AddAuthentication().AddAcme(a => { });")]
    [InlineData("builder.AddLeveeHost(host => host.Identity(o => { }, auth => auth.AddCookie(\"session\").AddBearerToken()));")]
    public async Task A_Host_declaring_external_logins_or_adding_no_external_scheme_builds(string body)
    {
        var host = await HostAsync(body + "\napp.MapLeveeHost();");

        Assert.Empty(Messages(host, "LEVEE280"));
    }

    [Fact]
    public async Task A_Host_not_serving_sign_in_adds_any_scheme()
    {
        var packages = await Packages.Value;
        var web = await Compile("Host", "Acme.Web", """
            using Microsoft.Extensions.DependencyInjection;
            namespace Acme.Web;
            internal static class Program
            {
                public static void Serve(IServiceCollection services) => services.AddAuthentication().AddOAuth("sso", o => { });
            }
            """, packages[..3]);

        Assert.Empty(Messages(web, "LEVEE280"));
    }

    [Theory]
    [InlineData("Tool")]
    [InlineData("Composition")]
    public async Task Nothing_but_a_Host_gets_an_activation(string role)
    {
        var packages = await Packages.Value;
        var built = await Compile(role, "Acme." + role, "namespace Acme;\ninternal static class Nothing { }", packages);

        Assert.DoesNotContain(built.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.Host.g.cs", StringComparison.Ordinal));
    }

    /// <summary>
    /// A Host serving Levee.Inbound's side alone, which brings no scheme, as LEVEE196's Fix writes it: activated, its
    /// authentication and authorization used, then mapped; its pipeline built, it doesn't throw for a service none registered.
    /// </summary>
    [Fact]
    public async Task A_Host_serving_inbound_alone_builds_the_pipeline_its_mapping_runs_after()
    {
        var packages = await Packages.Value;
        var composition = await Compile("Composition", "Acme.Composition", "namespace Acme.Composition;\ninternal static class Nothing { }", packages[2]);
        Assert.Empty(composition.Errors);
        var host = await Compile("Host", "Acme.Inbound.Host", """
            using Levee.Generated;
            using Microsoft.AspNetCore.Builder;
            namespace Acme.Host;
            public static class Program
            {
                public static void Serve()
                {
                    var builder = WebApplication.CreateBuilder();
                    builder.AddLeveeHost();
                    var app = builder.Build();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.MapLeveeHost();
                    ((IApplicationBuilder)app).Build();
                }
            }
            """, packages[2], packages[5], composition.Reference());
        Assert.Empty(host.Errors);
        using var image = new MemoryStream();
        Assert.True(host.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var assembly = new System.Runtime.Loader.AssemblyLoadContext("inbound-host", isCollectible: true).LoadFromStream(new MemoryStream(image.ToArray()));

        var served = Record.Exception(() => assembly.GetType("Acme.Host.Program")!.GetMethod("Serve")!.Invoke(null, null));

        Assert.Null(served?.InnerException ?? served);
    }

    [Fact]
    public async Task A_Host_referencing_no_Host_side_gets_none()
    {
        var packages = await Packages.Value;
        var worker = await Compile("Host", "Acme.Worker", "namespace Acme.Worker;\ninternal static class Program { }", packages[..3]);

        Assert.DoesNotContain(worker.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.Host.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_sides_choice_in_AddLeveeHost_without_its_package_names_the_package()
    {
        var packages = await Packages.Value;
        // The Host references API keys' side alone: o.Identity has no slot to bind to.
        var host = await Compile("Host", "Acme.Host", """
            using Levee.Generated;
            using Microsoft.AspNetCore.Builder;
            namespace Acme.Host;
            internal static class Program
            {
                public static void Serve(WebApplicationBuilder builder) => builder.AddLeveeHost(o => o.ApiKeys().Identity(i => { }));
            }
            """, packages[0], packages[1], packages[2], packages[4]);

        Assert.Contains(Messages(host, "LEVEE235"), m => m.Contains("calls Identity, which Levee.Identity.Host declares", StringComparison.Ordinal));
    }
}
