using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>A kept answer is a read's, its time is its reply's, said in the action's own static read, and its request carries no secret.</summary>
public sealed class KeptAnswerRuleTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);
    private static readonly MetadataReference Factory = MetadataReference.CreateFromFile(typeof(System.Net.Http.IHttpClientFactory).Assembly.Location);

    private static async Task<IReadOnlyList<string>> RaisedAsync(string id, string actions)
    {
        var output = await Probe.CompileAsync("Adapter", $$"""
            using System;
            using System.Net;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;

            public sealed record Valuation(string Address, decimal Value);

            public sealed record Area(string Zip);

            public sealed record Login(string User, [property: Secret] string Password);

            public sealed record Settings(string Url, [property: Secret] string Token);

            [Provider("appraiser", Dev = DevUses.Sandbox)]
            public sealed class Appraiser(ProviderClient<Appraiser> vendor, Settings settings)
            {
                {{actions}}
            }
            """, "App", Levee, Http, Factory);
        return [.. output.Errors.Where(d => d.Id == id).Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];
    }

    private const string Kept = """
        [ProviderAction("detail", Acts.Reads, Billed = true, Keeps = true)]
        public Task<Result<Valuation>> DetailAsync(string address, CancellationToken ct) =>
            vendor.SendAsync(ProviderRequest.Get($"avm/{address}"), static reply => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(14)), ct);
        """;

    [Fact]
    public async Task A_kept_read_raises_nothing()
    {
        Assert.Empty(await RaisedAsync("LEVEE290", Kept));
        Assert.Empty(await RaisedAsync("LEVEE291", Kept));
        Assert.Empty(await RaisedAsync("LEVEE292", Kept));
    }

    [Fact]
    public async Task Keeps_on_a_change_is_refused()
    {
        var raised = await RaisedAsync("LEVEE290", """
            [ProviderAction("order", Acts.Idempotently, Keeps = true)]
            public Task<Result<Valuation>> OrderAsync(CancellationToken ct) =>
                vendor.SendAsync(ProviderRequest.Post("orders"), static reply => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(1)), ct);
            """);

        Assert.Equal("OrderAsync keeps its answer (Keeps = true) and acts as Acts.Idempotently", Assert.Single(raised).Split(':')[0]);
    }

    [Theory]
    [InlineData("KeepsAcrossScopes = true")]
    [InlineData("KeepsVersion = 2")]
    public async Task How_an_answer_is_kept_without_Keeps_is_refused(string how)
    {
        var raised = await RaisedAsync("LEVEE290", $$"""
            [ProviderAction("detail", Acts.Reads, {{how}})]
            public Task<Result<Valuation>> DetailAsync(CancellationToken ct) => vendor.SendAsync<Valuation>(ProviderRequest.Get("avm"), ct);
            """);

        Assert.StartsWith($"DetailAsync sets {how.Split(' ')[0]} without Keeps = true", Assert.Single(raised), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeepFor_outside_a_kept_action_is_refused()
    {
        var raised = await RaisedAsync("LEVEE291", """
            [ProviderAction("detail", Acts.Reads)]
            public Task<Result<Valuation>> DetailAsync(CancellationToken ct) =>
                vendor.SendAsync(ProviderRequest.Get("avm"), static reply => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(1)), ct);
            """);

        Assert.StartsWith("DetailAsync keeps a reply with KeepFor outside the read of an action marked Keeps = true", Assert.Single(raised), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_kept_action_with_no_KeepFor_is_refused()
    {
        var raised = await RaisedAsync("LEVEE291", """
            [ProviderAction("detail", Acts.Reads, Keeps = true)]
            public Task<Result<Valuation>> DetailAsync(CancellationToken ct) => vendor.SendAsync<Valuation>(ProviderRequest.Get("avm"), ct);
            """);

        Assert.StartsWith("DetailAsync is marked Keeps = true, and no read of its says how long", Assert.Single(raised), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_kept_actions_read_that_isnt_static_is_refused()
    {
        var raised = await RaisedAsync("LEVEE291", """
            [ProviderAction("detail", Acts.Reads, Keeps = true)]
            public Task<Result<Valuation>> DetailAsync(string caller, CancellationToken ct) =>
                vendor.SendAsync(ProviderRequest.Get("avm"), reply => reply.Read<Valuation>().Map(v => v with { Address = caller }).KeepFor(TimeSpan.FromDays(1)), ct);
            """);

        Assert.StartsWith("DetailAsync keeps its answer, and its read isn't a static lambda in its send", Assert.Single(raised), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_kept_actions_read_written_as_a_method_is_refused_once_and_its_KeepFor_where_it_is()
    {
        var raised = await RaisedAsync("LEVEE291", """
            [ProviderAction("detail", Acts.Reads, Keeps = true)]
            public Task<Result<Valuation>> DetailAsync(CancellationToken ct) => vendor.SendAsync(ProviderRequest.Get("avm"), Read, ct);

            private static Kept<Valuation> Read(ProviderReply reply) => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(1));
            """);

        Assert.Equal(2, raised.Count);
        Assert.Contains(raised, r => r.StartsWith("DetailAsync keeps its answer, and its read isn't a static lambda in its send", StringComparison.Ordinal));
        Assert.Contains(raised, r => r.StartsWith("Read keeps a reply with KeepFor outside the read of an action marked Keeps = true", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""vendor.SendAsync(ProviderRequest.Post("login", new Login("ada", "pw")), static reply => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(1)), ct)""", "Login.Password")]
    [InlineData("""vendor.SendAsync(ProviderRequest.Get("avm").WithQuery("token", settings.Token), static reply => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(1)), ct)""", "Settings.Token")]
    public async Task A_secret_in_a_kept_request_is_refused(string send, string secret)
    {
        var raised = await RaisedAsync("LEVEE292", $$"""
            [ProviderAction("detail", Acts.Reads, Keeps = true)]
            public Task<Result<Valuation>> DetailAsync(CancellationToken ct) => {{send}};
            """);

        Assert.StartsWith($"DetailAsync keeps its answer, and its request carries {secret}, a secret", Assert.Single(raised), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_secret_put_in_by_a_helper_or_a_local_is_refused()
    {
        var raised = await RaisedAsync("LEVEE292", """
            [ProviderAction("detail", Acts.Reads, Keeps = true)]
            public Task<Result<Valuation>> DetailAsync(CancellationToken ct) =>
                vendor.SendAsync(Detail(), static reply => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(1)), ct);

            [ProviderAction("area", Acts.Reads, Keeps = true)]
            public Task<Result<Valuation>> AreaAsync(CancellationToken ct)
            {
                var token = settings.Token;
                return vendor.SendAsync(ProviderRequest.Get("area").WithHeader("X-Token", token), static reply => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(1)), ct);
            }

            private ProviderRequest Detail() => ProviderRequest.Get("avm").WithQuery("token", settings.Token);
            """);

        Assert.Equal(2, raised.Count);
        Assert.Contains(raised, r => r.StartsWith("DetailAsync keeps its answer, and its request carries Settings.Token, through Detail", StringComparison.Ordinal));
        Assert.Contains(raised, r => r.StartsWith("AreaAsync keeps its answer, and its request carries Settings.Token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_secret_sent_as_the_credential_or_a_secret_free_body_raises_nothing()
    {
        Assert.Empty(await RaisedAsync("LEVEE292", """
            [ProviderAction("detail", Acts.Reads, Keeps = true)]
            public Task<Result<Valuation>> DetailAsync(CancellationToken ct) =>
                vendor.SendAsync(ProviderRequest.Post("search", new Area("10001")).WithCredential(ProviderCredential.Header("platform", "X-Api-Key", settings.Token)),
                    static reply => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(1)), ct);
            """));
    }
}
