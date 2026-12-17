using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE250, LEVEE251 and LEVEE252: a user's authorization request, its PKCE verifier and its callback are Levee's, never an
/// outbound request, a verifier or a callback the app makes.
/// </summary>
public sealed class ConsentRuleTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);

    // What builds an outbound request, by the names the rule reads: ASP.NET Core's own, stood in for so any role compiles them.
    private const string Outbound = """
        public static class Results { public static object Redirect(string url) => url; }
        public static class QueryHelpers { public static string AddQueryString(string uri, string name, string value) => uri; }
        public sealed class QueryBuilder : IEnumerable<KeyValuePair<string, string>>
        {
            public void Add(string key, string value) { }
            public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => throw new NotImplementedException();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }
        public static class Log { public static void Write(string message) { } }
        """;

    private static async Task<IReadOnlyList<string>> CompileAsync(string role, string body, params MetadataReference[] references) =>
        [.. (await Probe.CompileAsync(role, $$"""
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;

            {{Outbound}}

            public static class Consent
            {
                {{body}}
            }
            """, "App", [Levee, .. references])).Errors.Where(d => d.Id is "LEVEE250" or "LEVEE251" or "LEVEE252").Select(d => d.Id)];

    [Theory]
    [InlineData("""public static object Go(string state) => Results.Redirect($"https://auth.example/authorize?response_type=code&client_id=app&state={state}");""")]
    [InlineData("""public static object Go(string challenge) => Results.Redirect("https://auth.example/authorize?client_id=app" + "&code_challenge=" + challenge);""")]
    [InlineData("""public static object Go(string state) { var url = $"https://auth.example/authorize?response_type=code&state={state}"; return Results.Redirect(url); }""")]
    [InlineData("""public static Uri Go(string challenge) => new($"https://auth.example/authorize?code_challenge={challenge}&code_challenge_method=S256");""")]
    [InlineData("""public static string Go(string challenge) => QueryHelpers.AddQueryString("https://auth.example/authorize", "code_challenge", challenge);""")]
    [InlineData("""public static KeyValuePair<string, string> Go() => KeyValuePair.Create("response_type", "code");""")]
    [InlineData("""public static QueryBuilder Go(string challenge) => new() { { "code_challenge", challenge } };""")]
    public async Task An_authorization_request_built_by_hand_is_refused(string body) =>
        Assert.Equal(["LEVEE250"], await CompileAsync("Web", body));

    [Theory]
    [InlineData("""public static void Go(string state) => Log.Write($"sent response_type=code with state {state}");""")]
    [InlineData("""public static readonly HashSet<string> Inbound = ["code_challenge", "response_type", "state"];""")]
    [InlineData("""public static string? Go(IReadOnlyDictionary<string, string> query) => query.TryGetValue("code_challenge", out var c) ? c : null;""")]
    [InlineData("""public static object Go(string code) => Results.Redirect($"/drive?code={code}");""")]
    [InlineData("""public static string Go() => QueryHelpers.AddQueryString("/docs", "field", "code_challenge");""")]
    [InlineData("""public static string Go() => QueryHelpers.AddQueryString("/docs", "field", "code_challenge=example");""")]
    [InlineData("""public static QueryBuilder Go() => new() { { "field", "code_challenge" } };""")]
    public async Task Text_that_builds_no_authorization_request_is_the_apps(string body) =>
        Assert.Empty(await CompileAsync("Web", body));

    [Theory]
    [InlineData("HostPart")]
    [InlineData("Projection")]
    [InlineData("Adapter")]
    public async Task An_authorization_request_is_refused_in_every_role_that_could_send_one(string role) =>
        Assert.Equal(["LEVEE250"], await CompileAsync(role, """public static object Go() => Results.Redirect("https://auth.example/authorize?response_type=code");"""));

    [Fact]
    public async Task A_verifier_of_the_apps_handed_to_the_exchange_is_refused_and_none_is_not()
    {
        var raised = await CompileAsync("Adapter", """
            public static Task<Result<Unit>> Mine(Levee.Http.AuthorizationCode<Consent.Api> consents, OAuthGrant grant, string code, string verifier, CancellationToken ct) =>
                consents.ConsentAsync(grant, code, ct, verifier);

            public static Task<Result<Unit>> Without(Levee.Http.AuthorizationCode<Consent.Api> consents, OAuthGrant grant, string code, CancellationToken ct) =>
                consents.ConsentAsync(grant, code, ct);

            public static Task<Result<Unit>> Finished(Levee.Http.AuthorizationCode<Consent.Api> consents, OAuthConsentCallback callback, CancellationToken ct) =>
                consents.FinishAsync(callback, ct);

            public sealed class Api;
            """, Http);

        Assert.Equal(["LEVEE251"], raised);
    }

    [Theory]
    [InlineData("Web", """public static OAuthConsentCallback Go(string scope, string state, string code) => new(scope, state, code);""")]
    [InlineData("HostPart", """public static OAuthConsentCallback Go(OAuthConsentCallback callback) => callback with { Code = "another" };""")]
    [InlineData("Application", """public static OAuthConsentCallback Go(string state, string code) => new OAuthConsentCallback("acme", state, code);""")]
    public async Task A_callback_made_by_hand_is_refused(string role, string body) =>
        Assert.Equal(["LEVEE252"], await CompileAsync(role, body));

    [Fact]
    public async Task A_callback_handed_on_as_it_came_is_the_apps() =>
        Assert.Empty(await CompileAsync("Contracts", """public static string Scope(OAuthConsentCallback callback) => callback.Scope;"""));

    [Fact]
    public async Task A_test_makes_a_callback_and_a_request_as_it_likes() =>
        Assert.Empty(await CompileAsync("PipelineTest", """
            public static OAuthConsentCallback Go(string state) => new("acme", state, "code-1");

            public static object Url() => Results.Redirect("https://auth.example/authorize?response_type=code");
            """));

    /// <summary>ASP.NET Core's routing, and the one call each package maps a consent by, as their assemblies name them.</summary>
    private static readonly Lazy<Task<(MetadataReference Routing, MetadataReference Web, MetadataReference Host)>> Packages = new(async () =>
    {
        var routing = (await Probe.CompileAsync("", """
            namespace Microsoft.AspNetCore.Routing { public interface IEndpointRouteBuilder { } }
            namespace Microsoft.AspNetCore.Builder { public sealed class WebApplication : Microsoft.AspNetCore.Routing.IEndpointRouteBuilder { } }
            """, "Microsoft.AspNetCore.Routing")).Reference();
        var web = (await Probe.CompileAsync("", """
            namespace Levee.Web
            {
                public abstract class LeveePage<TState> { }
                public sealed class ConsentFormState { }
                public sealed class LeveeConsentBuilder { }
                public static class LeveeConsentEndpointRouteBuilderExtensions
                {
                    public static LeveeConsentBuilder MapLeveeConsent<TPage>(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string path, System.Delegate begin,
                        string callback, System.Func<Levee.OAuthConsentCallback, Levee.IOperation<Levee.Unit>> finish) where TPage : LeveePage<ConsentFormState> => new();
                }
            }
            """, "Levee.Web", Levee, routing)).Reference();
        var host = (await Probe.CompileAsync("", """
            namespace Levee.AspNetCore
            {
                public sealed class LeveeConsentBuilder { }
                public static class LeveeConsentEndpointRouteBuilderExtensions
                {
                    public static LeveeConsentBuilder MapLeveeConsent(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string path, System.Delegate begin,
                        string callback, System.Func<Levee.OAuthConsentCallback, Levee.IOperation<Levee.Unit>> finish, string scheme,
                        System.Func<System.Security.Claims.ClaimsPrincipal, Levee.Principal?> caller) => new();
                }
            }
            """, "Levee.AspNetCore", Levee, routing)).Reference();
        return (routing, web, host);
    });

    /// <summary>
    /// <paramref name="body"/> in a method mapping on <c>app</c>, in a project referencing Levee.Web (<paramref name="host"/> false)
    /// or Levee.AspNetCore: LEVEE253 alone, whatever else the compiler says of a call that doesn't bind.
    /// </summary>
    private static async Task<IReadOnlyList<string>> MappedAsync(bool host, string body, string usings = "", params MetadataReference[] more)
    {
        var (routing, web, aspNetCore) = await Packages.Value;
        var output = await Probe.CompileAsync(host ? "Host" : "Web", $$"""
            using System;
            using System.Security.Claims;
            using Levee;
            using {{(host ? "Levee.AspNetCore" : "Levee.Web")}};
            using Microsoft.AspNetCore.Builder;
            {{usings}}

            public sealed record Connect : IOperation<OAuthConsentRequest>;

            public sealed record Finish(OAuthConsentCallback Callback) : IOperation<Unit>
            {
                public static IOperation<Unit> Of(OAuthConsentCallback callback) => new Finish(callback);
            }

            {{(host ? "" : "public sealed class Page : LeveePage<ConsentFormState>;")}}

            public static class Mine
            {
                public static void MapLeveeConsent(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app, string callback) { }

                public static class LeveeConsent
                {
                    public static void Begin() { }
                }
            }

            public static class Mapping
            {
                public static void Map(WebApplication app)
                {
                    {{body}}
                }
            }
            """, "App", [Levee, routing, host ? aspNetCore : web, .. more]);
        return [.. output.Errors.Where(d => d.Id == "LEVEE253").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];
    }

    [Theory]
    [InlineData(false, """app.MapLeveeConsent("/drive/callback", callback => new Finish(callback));""")]
    [InlineData(false, """app.MapLeveeConsent("/drive/callback", Finish.Of);""")]
    [InlineData(false, """Func<string, object> begin = tenant => LeveeConsent.Begin(new Connect(), $"/{tenant}/drive");""")]
    [InlineData(true, """app.MapLeveeConsent("/drive/callback", callback => new Finish(callback), http => (Principal?)null);""")]
    [InlineData(true, """app.MapLeveeConsent("/drive/callback", (OAuthConsentCallback c) => new Finish(c), "Session", p => null);""")]
    [InlineData(true, """app.MapLeveeConsent(finish: c => new Finish(c), callback: "/drive/callback", scheme: "Session", caller: p => null);""")]
    [InlineData(true, """Func<OAuthConsentCallback, IOperation<Unit>> finish = c => new Finish(c); app.MapLeveeConsent("/drive/callback", finish, "Session", p => null);""")]
    [InlineData(true, """Func<string, object> begin = tenant => LeveeConsent.Begin(new Connect(), $"/{tenant}/drive", "Session", p => null);""")]
    [InlineData(false, """Func<string, object> begin = tenant => Levee.Web.LeveeConsent.Begin(new Connect(), $"/{tenant}/drive");""")]
    [InlineData(false, """Func<string, object> begin = tenant => global::Levee.Web.LeveeConsent.Begin(new Connect(), $"/{tenant}/drive");""")]
    [InlineData(true, """Func<string, object> begin = tenant => Levee.AspNetCore.LeveeConsent.Begin(new Connect(), $"/{tenant}/drive", "Session", p => null);""")]
    [InlineData(false, """LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(app, "/drive/callback", callback => new Finish(callback));""")]
    [InlineData(true, """Levee.AspNetCore.LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(app, "/drive/callback", c => new Finish(c), "Session", p => null);""")]
    [InlineData(false, """LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(endpoints: app, callback: "/drive/callback", finish: c => new Finish(c));""")]
    [InlineData(false, """LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(finish: c => new Finish(c), endpoints: app, callback: "/drive/callback");""")]
    [InlineData(true, """LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(endpoints: app, "/drive/callback", c => new Finish(c), "Session", p => null);""")]
    [InlineData(true, """LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(app, "/drive/callback", caller: p => null, scheme: "Session", finish: c => new Finish(c));""")]
    [InlineData(true, """app.MapLeveeConsent("/drive/callback", caller: http => (Principal?)null, finish: c => new Finish(c));""")]
    public async Task A_consent_mapped_apart_as_before_names_the_one_call(bool host, string body)
    {
        var message = Assert.Single(await MappedAsync(host, body));

        Assert.Contains("as before 0.18", message, StringComparison.Ordinal);
        Assert.Contains("Fix: map all three at once", message, StringComparison.Ordinal);
        // A Host serving no Levee.Identity names its own cookie's scheme and mapper; a web, neither.
        Assert.Equal(host, message.Contains("callback => new <YourFinish>(callback), \"<your-cookie-scheme>\", <YourCaller>)", StringComparison.Ordinal));
        // A Host's form may be its own page or, with none, Levee's plain one: both shapes, the plain one's overload untyped.
        Assert.Equal(host, message.Contains("where the Host has no page of its own for the form, Levee's plain one, app.MapLeveeConsent(\"<your-form-path>\", (string <yourKey>) => new <YourConnect>(<yourKey>), \"<your-callback>\", callback => new <YourFinish>(callback), \"<your-cookie-scheme>\", <YourCaller>)",
            StringComparison.Ordinal));
        Assert.Equal(!host, message.Contains("callback => new <YourFinish>(callback)); then", StringComparison.Ordinal));
        Assert.DoesNotContain("LeveeIdentitySession", message, StringComparison.Ordinal);
    }

    /// <summary>A Host serving Levee.Identity is told its session's scheme and mapper; a project referencing both packages, each one's call.</summary>
    [Fact]
    public async Task A_consent_mapped_apart_is_told_the_one_call_of_the_package_it_maps_with()
    {
        var (_, web, _) = await Packages.Value;
        var identity = (await Probe.CompileAsync("", "namespace Levee.Identity { public static class LeveeIdentitySession { public const string Scheme = \"Levee.Session\"; } }",
            "Levee.Identity.Host", Levee)).Reference();
        var served = Assert.Single(await MappedAsync(true, """app.MapLeveeConsent("/drive/callback", callback => new Finish(callback), "Session", p => null);""", "", identity));
        var both = Assert.Single(await MappedAsync(true, """app.MapLeveeConsent("/drive/callback", callback => new Finish(callback), http => (Principal?)null);""", "", web));

        Assert.Contains("callback => new <YourFinish>(callback), LeveeIdentitySession.Scheme, LeveeSignIn.Principal)", served, StringComparison.Ordinal);
        Assert.Contains("Fix: map all three at once, the form's page at your form's path, its POST the begin, in a web (Levee.Web), app.MapLeveeConsent<YourFormPage>(", both,
            StringComparison.Ordinal);
        Assert.Contains("callback => new <YourFinish>(callback)); in a Host (Levee.AspNetCore), app.MapLeveeConsent<YourFormPage>(", both, StringComparison.Ordinal);
    }

    /// <summary>
    /// Where both packages are referenced, the extension's class a static call names is its package: the Host's removed scheme
    /// and mapper overload is the Host's, though the web's new call takes as many arguments; the web's class takes only its own.
    /// </summary>
    [Theory]
    [InlineData("""Levee.AspNetCore.LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(app, "/drive/callback", c => new Finish(c), "Session", p => null);""", true)]
    [InlineData("""Levee.AspNetCore.LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(endpoints: app, caller: p => null, scheme: "Session", callback: "/drive/callback", finish: c => new Finish(c));""", true)]
    [InlineData("""Levee.Web.LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(app, "/drive/callback", c => new Finish(c));""", true)]
    [InlineData("""Levee.Web.LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(app, "/drive/callback", c => new Finish(c), "Session", p => null);""", false)]
    public async Task A_static_call_naming_its_packages_class_is_held_to_that_packages_removed_overloads(string body, bool removed)
    {
        var (_, web, _) = await Packages.Value;

        Assert.Equal(removed ? 1 : 0, (await MappedAsync(true, body, "", web)).Count);
    }

    [Theory]
    [InlineData(false, "using Begun = Levee.Web.LeveeConsent;")]
    [InlineData(true, "using Begun = global::Levee.AspNetCore.LeveeConsent;")]
    public async Task A_consent_begun_through_an_alias_of_the_removed_type_names_the_one_call(bool host, string alias) =>
        Assert.Contains("LeveeConsent.Begin", Assert.Single(await MappedAsync(host,
            host ? """Func<string, object> begin = tenant => Begun.Begin(new Connect(), $"/{tenant}/drive", "Session", p => null);"""
                : """Func<string, object> begin = tenant => Begun.Begin(new Connect(), $"/{tenant}/drive");""", alias)), StringComparison.Ordinal);

    [Theory]
    [InlineData(false, """app.MapLeveeConsent<Page>("/{tenant}/drive", (string tenant) => new Connect(), "/drive/callback", c => new Finish(c));""")]
    [InlineData(false, """app.MapLeveeConsent("/{tenant}/drive", (string tenant) => new Connect(), "/drive/callback", c => new Finish(c));""")]
    [InlineData(true, """app.MapLeveeConsent("/{tenant}/drive", (string tenant) => new Connect(), "/drive/callback", c => new Finish(c), "Session", p => null);""")]
    [InlineData(true, """app.MapLeveeConsent("/{tenant}/drive", tenant => 42, "/drive/callback", c => new Finish(c), "Session", p => null);""")]
    [InlineData(true, """app.MapLeveeConsent("/{tenant}/drive", (string tenant) => new Connect(), "/drive/callback", c => new Finish(c));""")]
    [InlineData(true, """const string Callback = "/drive/callback"; app.MapLeveeConsent("/{tenant}/drive", Finish.Of, Callback, c => new Finish(c));""")]
    [InlineData(true, """app.MapLeveeConsent(path: "/{tenant}/drive", begin: () => new Connect(), callback: "/drive/callback");""")]
    [InlineData(true, """Mine.MapLeveeConsent(app, "/drive/callback"); Mine.LeveeConsent.Begin();""")]
    [InlineData(false, """LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent<Page>(app, "/{tenant}/drive", (string tenant) => new Connect(), "/drive/callback", c => new Finish(c));""")]
    [InlineData(true, """LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(endpoints: app, path: "/{tenant}/drive", begin: () => new Connect(), callback: "/drive/callback");""")]
    [InlineData(true, """app.MapLeveeConsent(callback: "/drive/callback", callback: "/again", finish: c => new Finish(c));""")]
    public async Task The_one_call_and_its_mistakes_and_an_apps_own_are_the_compilers(bool host, string body) =>
        Assert.Empty(await MappedAsync(host, body));
}
