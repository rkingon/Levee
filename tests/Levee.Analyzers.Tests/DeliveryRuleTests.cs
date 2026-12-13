using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>A delivery and its capture, as the source says them: a capture names a declared delivery, and a delivery is an action.</summary>
public sealed class DeliveryRuleTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);
    private static readonly MetadataReference Injection = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location);

    private static async Task<List<Diagnostic>> Refused(string source, string role = "Adapter")
    {
        var output = await Probe.CompileAsync(role, $$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;
            using Microsoft.Extensions.DependencyInjection;

            namespace App.Adapters;

            public sealed record AcmeText(string To, string Body);

            [Provider("acme_texts", Dev = DevUses.Drop)]
            public sealed class AcmeTextsApi(ProviderClient<AcmeTextsApi> acme)
            {
                [ProviderAction("texts.send", Acts.ByKey), Delivers(DeliveryChannel.Sms)]
                public Task<Result<Unit>> SendAsync(AcmeText text, [SendId] string sendId, CancellationToken ct) =>
                    acme.SendAsync<Unit>(ProviderRequest.Post("texts", text).WithIdempotencyKey(sendId), ct);

                [ProviderAction("texts.cancel", Acts.Idempotently)]
                public Task<Result<Unit>> CancelAsync(string id, CancellationToken ct) => acme.SendAsync<Unit>(ProviderRequest.Delete($"texts/{id}"), ct);
            }

            {{source}}
            """, "App.Adapters", Levee, Http, Injection);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        return [.. output.Errors.Where(d => d.Id is "LEVEE208" or "LEVEE209")];
    }

    [Fact]
    public async Task A_capture_naming_a_declared_delivery_builds()
    {
        Assert.Empty(await Refused("""
            public static class Setup
            {
                public static void Add(IServiceCollection services) =>
                    services.AddLeveeDelivery<AcmeTextsApi, AcmeText>(nameof(AcmeTextsApi.SendAsync), t => new DevDelivery([t.To]) { Text = t.Body });
            }
            """));
    }

    [Fact]
    public async Task A_capture_naming_an_action_not_declared_a_delivery_is_refused()
    {
        var refused = Assert.Single(await Refused("""
            public static class Setup
            {
                public static void Add(IServiceCollection services) =>
                    services.AddLeveeDelivery<AcmeTextsApi, AcmeText>(nameof(AcmeTextsApi.CancelAsync), t => new DevDelivery([t.To]));
            }
            """));

        Assert.Equal("LEVEE208", refused.Id);
        Assert.StartsWith("AddLeveeDelivery<AcmeTextsApi, ...> names CancelAsync", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_capture_naming_no_method_by_a_constant_is_refused()
    {
        Assert.Equal("LEVEE208", Assert.Single(await Refused("""
            public static class Setup
            {
                public static void Add(IServiceCollection services) =>
                    services.AddLeveeDelivery<AcmeTextsApi, AcmeText>("SendAsnyc", t => new DevDelivery([t.To]));
            }
            """)).Id);
    }

    [Fact]
    public async Task A_capture_the_source_doesnt_say_whole_is_left_to_the_Host()
    {
        Assert.Empty(await Refused("""
            public static class Setup
            {
                public static void Add<TClient>(IServiceCollection services, string action)
                    where TClient : class =>
                    services.AddLeveeDelivery<TClient, AcmeText>(action, t => new DevDelivery([t.To]));
            }
            """));
    }

    [Fact]
    public async Task A_delivery_that_isnt_an_action_is_refused()
    {
        var refused = Assert.Single(await Refused("""
            [Provider("acme_push", Dev = DevUses.Drop)]
            public sealed class AcmePushApi(ProviderClient<AcmePushApi> acme)
            {
                [ProviderAction("devices.read", Acts.Reads)]
                public Task<Result<Unit>> PingAsync(CancellationToken ct) => acme.SendAsync<Unit>(ProviderRequest.Get("devices"), ct);

                [Delivers(DeliveryChannel.Push)]
                public Task<Result<Unit>> NotifyAsync(string device, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
            }
            """));

        Assert.Equal("LEVEE209", refused.Id);
        Assert.StartsWith("AcmePushApi.NotifyAsync is marked [Delivers] and isn't one of AcmePushApi's actions", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_test_projects_capture_isnt_held()
    {
        Assert.Empty(await Refused("""
            public static class Setup
            {
                public static void Add(IServiceCollection services) =>
                    services.AddLeveeDelivery<AcmeTextsApi, AcmeText>(nameof(AcmeTextsApi.CancelAsync), t => new DevDelivery([t.To]));
            }
            """, role: "Test"));
    }
}
