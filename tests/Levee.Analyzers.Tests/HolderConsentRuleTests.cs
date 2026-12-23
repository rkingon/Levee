using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE254: a person's consent for a holder is begun and finished under one access word, both declaring
/// <c>Holders = Holders.Consent</c>, judged for each begin a mapping maps against the finish it sends.
/// </summary>
public sealed class HolderConsentRuleTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);

    /// <summary>ASP.NET Core's routing, and each package's consent mapping, its builder's forms among it.</summary>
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
                public sealed class LeveeConsentBuilder
                {
                    public LeveeConsentBuilder Form<TPage>(string path, System.Delegate begin) where TPage : LeveePage<ConsentFormState> => this;
                }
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
                public sealed class LeveeConsentBuilder
                {
                    public LeveeConsentBuilder Form(string path, System.Delegate begin) => this;
                }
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

    private const string Operations = """
        [Operation("agents.drive_connect", "admin", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent)]
        public sealed record ConnectAgent(string Tenant, string Agent) : IOperation<OAuthConsentRequest>, IScopedOperation, IHeldOperation
        {
            string IScopedOperation.ScopeKey => Tenant;
            string? IHeldOperation.HolderKey => Agent;
        }

        [Operation("agents.drive_connect_member", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent)]
        public sealed record ConnectAgentAsMember(string Tenant, string Agent) : IOperation<OAuthConsentRequest>, IScopedOperation, IHeldOperation
        {
            string IScopedOperation.ScopeKey => Tenant;
            string? IHeldOperation.HolderKey => Agent;
        }

        [Operation("agents.drive_consent", "admin", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Holders = Holders.Consent)]
        public sealed record FinishAgent(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation, IHeldOperation
        {
            string IScopedOperation.ScopeKey => Callback.Scope;
            string? IHeldOperation.HolderKey => Callback.Holder;

            public static FinishAgent Of(OAuthConsentCallback callback) => new(callback);

            public static IOperation<Unit> Erased(OAuthConsentCallback callback) => new FinishAgent(callback);
        }

        [Operation("agents.drive_consent_member", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Holders = Holders.Consent)]
        public sealed record FinishAgentAsMember(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation, IHeldOperation
        {
            string IScopedOperation.ScopeKey => Callback.Scope;
            string? IHeldOperation.HolderKey => Callback.Holder;
        }

        [Operation("drive.connect", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
        public sealed record Connect(string Tenant) : IOperation<OAuthConsentRequest>, IScopedOperation
        {
            string IScopedOperation.ScopeKey => Tenant;
        }

        [Operation("drive.consent", "admin", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
        public sealed record Finish(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation
        {
            string IScopedOperation.ScopeKey => Callback.Scope;

            public static IOperation<Unit> Erased(OAuthConsentCallback callback) => new Finish(callback);
        }
        """;

    /// <summary><paramref name="body"/> in a method mapping on <c>app</c>, in a web's project or a Host's: LEVEE254's messages alone.</summary>
    private static async Task<IReadOnlyList<string>> MappedAsync(bool host, string body)
    {
        var (routing, web, aspNetCore) = await Packages.Value;
        var output = await Probe.CompileAsync(host ? "Host" : "Web", $$"""
            using System;
            using Levee;
            using {{(host ? "Levee.AspNetCore" : "Levee.Web")}};
            using Microsoft.AspNetCore.Builder;

            {{Operations}}

            {{(host ? "" : "public sealed class Page : LeveePage<ConsentFormState>;")}}

            public static class Mapping
            {
                public static void Map(WebApplication app)
                {
                    {{body}}
                }
            }
            """, "App", [Levee, routing, host ? aspNetCore : web]);
        return [.. output.Errors.Where(d => d.Id == "LEVEE254").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];
    }

    private const string Web = """app.MapLeveeConsent<Page>("/{tenant}/agents/{agent}/drive", (string tenant, string agent) => new ConnectAgent(tenant, agent), "/agents/drive/callback", """;

    private const string Host = """app.MapLeveeConsent("/{tenant}/agents/{agent}/drive", (string tenant, string agent) => new ConnectAgent(tenant, agent), "/agents/drive/callback", """;

    [Theory]
    [InlineData(false, Web + """c => new FinishAgent(c));""")]
    [InlineData(true, Host + """c => new FinishAgent(c), "Session", p => null);""")]
    [InlineData(false, Web + """FinishAgent.Of);""")]
    [InlineData(true, Host + """FinishAgent.Of, "Session", p => null).Form("/{tenant}/agents/{agent}/drive/again", (string tenant, string agent) => new ConnectAgent(tenant, agent));""")]
    [InlineData(false, """app.MapLeveeConsent<Page>("/{tenant}/drive", (string tenant) => new Connect(tenant), "/drive/callback", Finish.Erased);""")]
    [InlineData(false, """app.MapLeveeConsent<Page>("/{tenant}/drive", (string tenant) => new Connect(tenant), "/drive/callback", c => new Finish(c));""")]
    public async Task A_consent_for_a_holder_begun_and_finished_under_one_word_or_none_for_a_holder_maps(bool host, string body) =>
        Assert.Empty(await MappedAsync(host, body));

    [Theory]
    [InlineData(false, Web + """c => new FinishAgentAsMember(c));""", "declare the access words 'admin' and 'member'")]
    [InlineData(true, Host + """c => new FinishAgentAsMember(c), "Session", p => null);""", "declare the access words 'admin' and 'member'")]
    [InlineData(false, Web + """c => new Finish(c));""", "ConnectAgent consents for a holder (Holders.Consent) and Finish doesn't")]
    [InlineData(false, """app.MapLeveeConsent<Page>("/{tenant}/drive", (string tenant) => new Connect(tenant), "/drive/callback", c => new FinishAgent(c));""",
        "FinishAgent consents for a holder (Holders.Consent) and Connect doesn't")]
    [InlineData(false, Web + """FinishAgent.Erased);""", "one of them consents for a holder (Holders.Consent) and the other can't be told")]
    [InlineData(true, Host + """c => new FinishAgent(c), "Session", p => null).Form("/{tenant}/agents/{agent}/drive/member", (string tenant, string agent) => new ConnectAgentAsMember(tenant, agent));""",
        "declare the access words 'member' and 'admin'")]
    [InlineData(true, """var consent = """ + Host + """c => new FinishAgent(c), "Session", p => null); consent.Form("/{tenant}/agents/{agent}/drive/member", (string tenant, string agent) => new ConnectAgentAsMember(tenant, agent));""",
        "declare the access words 'member' and 'admin'")]
    public async Task A_consent_for_a_holder_begun_and_finished_otherwise_is_refused(bool host, string body, string why)
    {
        var message = Assert.Single(await MappedAsync(host, body));

        Assert.Contains(why, message, StringComparison.Ordinal);
        Assert.Contains("Fix: declare both so", message, StringComparison.Ordinal);
        Assert.Contains("Holders = Holders.Consent)] on the finish", message, StringComparison.Ordinal);
    }
}
