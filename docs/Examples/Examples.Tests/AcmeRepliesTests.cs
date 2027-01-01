using System.Net;
using Examples.Adapters;
using Examples.Application;
using Levee;
using Levee.Generated;
using Levee.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>The replies port through its Acme adapter, as the app composes it, over Acme's wire streaming its events.</summary>
public sealed class AcmeRepliesTests : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly VendorWire _acme;

    public AcmeRepliesTests()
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
        }).Build();
        var services = new ServiceCollection().AddLogging().AddLeveeOperations(configuration);
        _acme = services.AddLeveeVendorWire("acme_chat");
        _services = services.BuildServiceProvider();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    // begin-snippet: vendor-wire-stream
    [Fact]
    public async Task A_reply_is_read_as_Acme_streams_it_and_one_cut_off_fails_its_reader()
    {
        // As Acme writes each event on the wire: its records are the adapter's own, internal to it.
        _acme.Streams(HttpStatusCode.OK, events => events.EventData("""{"text":"Hel"}""").EventData("""{"text":"lo"}"""))
            .Streams(HttpStatusCode.OK, events => events.EventData("""{"text":"Hel"}""").BreaksOff());
        var replies = _services.GetRequiredService<IReplies>();

        var whole = new List<string>();
        await foreach (var piece in (await replies.ReplyAsync("Hi", Ct)).Value.WithCancellation(Ct))
        {
            whole.Add(piece);
        }
        var cut = await Assert.ThrowsAsync<OperationFailedException>(async () =>
        {
            await foreach (var _ in (await replies.ReplyAsync("Hi", Ct)).Value.WithCancellation(Ct))
            {
            }
        });

        Assert.Equal("Hello", string.Concat(whole));
        Assert.Equal(LeveeErrors.ProviderUnavailable, cut.Error.Code);
    }
    // end-snippet
}
