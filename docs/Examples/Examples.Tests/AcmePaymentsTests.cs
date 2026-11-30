using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Examples.Application;
using Levee;
using Levee.Generated;
using Levee.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>Acme's payments over the wire, faked: it answers each charge and keeps the key each was sent with.</summary>
internal sealed class FakeAcmePay : HttpMessageHandler
{
    public ConcurrentQueue<(string Uri, string? Key)> Sent { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Sent.Enqueue((request.RequestUri!.ToString(), request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"id":"ch_1"}""", Encoding.UTF8, "application/json") });
    }
}

/// <summary>The payments port through its Acme adapter, as the app composes it: its keyed charge sent alone, as an External operation's handler sends it.</summary>
public sealed class AcmePaymentsTests : IDisposable
{
    private readonly FakeAcmePay _acme = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _acme.Dispose();

    private ServiceProvider Compose()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Providers:HomePrices"] = "embedded",
            ["Providers:Payments"] = "acme",
            ["AcmePay:Url"] = "https://pay.acme.test/",
            ["AcmePay:Key"] = "key-1",
        }).Build();
        var services = new ServiceCollection().AddLogging().AddLeveeOperations(configuration);
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => _acme));
        return services.BuildServiceProvider();
    }

    // begin-snippet: adapter-keyed-test
    [Fact]
    public async Task A_charge_is_sent_once_under_its_send_id()
    {
        await using var services = Compose();
        var payments = services.GetRequiredService<IPayments>();

        // Sent as production sends it: from an External operation's handler, the key held to the send id.
        using (AdapterOperation.Enter())
        {
            var charged = await payments.ChargeAsync(Guid.NewGuid(), 30m, "sub-1:2026-11", Ct);

            Assert.True(charged.IsSuccess, charged.Error?.Message);
        }
        Assert.Equal(("https://pay.acme.test/charges", "sub-1:2026-11"), Assert.Single(_acme.Sent));
    }
    // end-snippet

    [Fact]
    public async Task Outside_an_operation_a_keyed_charge_is_refused_before_anything_is_sent()
    {
        await using var services = Compose();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<IPayments>().ChargeAsync(Guid.NewGuid(), 30m, "sub-1:2026-11", Ct));

        Assert.Contains("is sent outside any operation's handler", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_acme.Sent);
    }
}
