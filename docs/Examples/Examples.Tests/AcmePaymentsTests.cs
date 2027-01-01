using System.Net;
using Examples.Application;
using Levee;
using Levee.Generated;
using Levee.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>The payments port through its Acme adapter, as the app composes it: its keyed charge sent alone, as an External operation's handler sends it.</summary>
public sealed class AcmePaymentsTests : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly VendorWire _acme;

    // begin-snippet: vendor-wire
    public AcmePaymentsTests()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Providers:ShippingRates"] = "embedded",
            ["Providers:Payments"] = "acme",
            ["Providers:Mail"] = "acme",
            ["AcmeMail:Key"] = "mail-key-1",
            ["AcmeTexts:Key"] = "texts-key-1",
            ["AcmeVerify:Key"] = "verify-key-1",
            ["AcmePay:Url"] = "https://pay.acme.test/",
            ["AcmePay:Key"] = "key-1",
            ["AcmePay:Calls:RetryDelay"] = "00:00:00",
        }).Build();
        var services = new ServiceCollection().AddLogging().AddLeveeOperations(configuration);
        _acme = services.AddLeveeVendorWire("acme_pay");
        _services = services.BuildServiceProvider();
    }
    // end-snippet

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    // begin-snippet: adapter-keyed-test
    [Fact]
    public async Task A_charge_is_sent_once_under_its_send_id()
    {
        _acme.AnswersJson(HttpStatusCode.OK, """{"id":"ch_1"}""");
        var payments = _services.GetRequiredService<IPayments>();

        // Sent as production sends it: from an External operation's handler, the key held to the send id.
        using (AdapterOperation.Enter())
        {
            var charged = await payments.ChargeAsync(Guid.NewGuid(), 30m, "sub-1:2026-11", Ct);

            Assert.True(charged.IsSuccess, charged.Error?.Message);
        }
        var sent = Assert.Single(_acme.Sent);
        Assert.Equal(("charges", "sub-1:2026-11"), (sent.Path, sent.SendId));
    }
    // end-snippet

    // begin-snippet: vendor-wire-retry
    [Fact]
    public async Task A_charge_Acme_failed_is_sent_again_under_its_one_key()
    {
        _acme.Answers(HttpStatusCode.ServiceUnavailable).AnswersJson(HttpStatusCode.OK, """{"id":"ch_1"}""");

        using (AdapterOperation.Enter())
        {
            var charged = await _services.GetRequiredService<IPayments>().ChargeAsync(Guid.NewGuid(), 30m, "sub-1:2026-11", Ct);

            Assert.True(charged.IsSuccess, charged.Error?.Message);
        }
        Assert.Equal([1, 2], _acme.Sent.Select(s => s.Attempt));
        Assert.Single(_acme.Sent.Select(s => s.Key).Distinct());
        Assert.True(_acme.Sent[1].Carries("Authorization", "Bearer key-1"));
    }
    // end-snippet

    [Fact]
    public async Task Outside_an_operation_a_keyed_charge_is_refused_before_anything_is_sent()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => _services.GetRequiredService<IPayments>().ChargeAsync(Guid.NewGuid(), 30m, "sub-1:2026-11", Ct));

        Assert.Contains("is sent outside any operation's handler", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_acme.Sent);
    }
}
