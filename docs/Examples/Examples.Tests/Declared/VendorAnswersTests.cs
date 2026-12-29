using System.Net;
using Examples.Adapters;
using Levee;
using Levee.Generated;
using Levee.Http;
using Levee.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>
/// Each answer a vendor client no port reaches yet reads by its status, through the client as the app composes it, over a fake
/// of each vendor's wire: what each status means is the client's, so each is answered here.
/// </summary>
public sealed class VendorAnswersTests : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly VendorWire _auth;
    private readonly VendorWire _lookups;
    private readonly VendorWire _reports;
    private readonly VendorWire _parts;
    private readonly VendorWire _post;
    private readonly VendorWire _avm;
    private readonly OnceRecorder _once;

    public VendorAnswersTests()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Providers:ShippingRates"] = "embedded",
            ["AcmeAuth:Url"] = "https://auth.acme.test/",
            ["AcmeLookups:Url"] = "https://api.acme.test/",
            ["AcmeReports:Url"] = "https://api.acme.test/",
            ["AcmeParts:Url"] = "https://api.acme.test/",
            ["Avm:Url"] = "https://api.avm.test/",
        }).Build();
        var services = new ServiceCollection().AddLogging().AddLeveeOperations(configuration);
        services.AddLeveeBilledSendRecorder();
        _auth = services.AddLeveeVendorWire("acme_auth");
        _lookups = services.AddLeveeVendorWire("acme_lookups");
        _reports = services.AddLeveeVendorWire("acme_reports");
        _parts = services.AddLeveeVendorWire("acme_parts");
        _post = services.AddLeveeVendorWire("acme_post");
        _avm = services.AddLeveeVendorWire("avm");
        // A kept answer is sealed in the store.
        services.AddDataProtection();
        _once = services.AddLeveeOnceRecorder();
        _services = services.BuildServiceProvider();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private T Client<T>()
        where T : notnull => _services.GetRequiredService<T>();

    [Fact]
    public async Task A_token_is_issued_for_an_assertion_and_a_refused_assertion_is_the_credentials_fault()
    {
        _auth.AnswersJson(HttpStatusCode.OK, """{"access_token":"t-1","expires_in":3600}""")
            .AnswersJson(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")
            .AnswersJson(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""");
        var auth = Client<AcmeAuthApi>();

        var issued = await auth.TokenAsync("assertion-1", Ct);
        var malformed = await auth.TokenAsync("assertion-2", Ct);
        var unknown = await auth.TokenAsync("assertion-3", Ct);

        Assert.Equal("t-1", issued.Value.AccessToken);
        Assert.Equal((LeveeErrors.ProviderCredentialRefused, LeveeErrors.ProviderCredentialRefused), (malformed.Error?.Code, unknown.Error?.Code));
    }

    [Fact]
    public async Task An_area_is_found_none_is_null_and_an_unknown_key_is_the_credentials_fault()
    {
        _lookups.AnswersJson(HttpStatusCode.OK, """{"city":"Springfield","state":"IL"}""")
            .AnswersJson(HttpStatusCode.NotFound, "{}")
            .AnswersJson(HttpStatusCode.Unauthorized, "{}");
        var lookups = Client<AcmeLookupsApi>();
        var key = ProviderCredential.Path("conn-1", "key-1");

        // A billed read is sent from an operation's handler, as production sends it.
        using (AdapterOperation.Enter())
        {
            var found = await lookups.AreaAsync("62701", key, Ct);
            var none = await lookups.AreaAsync("00000", key, Ct);
            var refused = await lookups.AreaAsync("62701", key, Ct);

            Assert.Equal(new AcmeArea("Springfield", "IL"), found.Value);
            Assert.Null(none.Value);
            Assert.Equal(LeveeErrors.ProviderCredentialRefused, refused.Error?.Code);
        }
    }

    [Fact]
    public async Task A_report_is_read_with_the_connections_token_and_a_token_refused_twice_is_the_credentials_fault()
    {
        _auth.AnswersJson(HttpStatusCode.OK, """{"access_token":"t-1","expires_in":3600}""").EveryTime();
        _reports.AnswersJson(HttpStatusCode.OK, """{"account":"acct-1","balance":12.5}""")
            .AnswersJson(HttpStatusCode.Unauthorized, "{}").EveryTime();
        var reports = Client<AcmeAccountReports>();

        using (AdapterOperation.Enter())
        {
            var balance = await reports.BalanceAsync("conn-1", "assertion-1", "acct-1", Ct);
            var refused = await reports.BalanceAsync("conn-1", "assertion-1", "acct-1", Ct);

            Assert.Equal(12.5m, balance.Value);
            Assert.Equal(LeveeErrors.ProviderCredentialRefused, refused.Error?.Code);
        }
    }

    [Fact]
    public async Task A_valuation_found_and_one_not_found_are_each_kept_and_asked_again_once_forgotten()
    {
        _avm.AnswersJson(HttpStatusCode.OK, """{"address":"1 Main St","value":350000}""")
            .Answers(HttpStatusCode.NotFound)
            .AnswersJson(HttpStatusCode.OK, """{"address":"1 Main St","value":360000}""");
        var avm = Client<AvmApi>();

        using (AdapterOperation.Enter())
        {
            var found = await avm.ValuationAsync("1 Main St", fresh: false, Ct);
            var none = await avm.ValuationAsync("9 Nowhere Rd", fresh: false, Ct);
            var kept = await avm.ValuationAsync("1 Main St", fresh: false, Ct);
            await avm.ForgetAsync("1 Main St", Ct);
            var asked = await avm.ValuationAsync("1 Main St", fresh: false, Ct);

            Assert.Equal((350000m, 350000m, 360000m), (found.Value!.Value, kept.Value!.Value, asked.Value!.Value));
            Assert.Null(none.Value);
            Assert.Equal(3, _avm.Sent.Count);
        }
    }

    [Fact]
    public async Task A_part_is_found_none_is_null_and_one_discontinued_is_the_callers_to_hear()
    {
        _parts.AnswersJson(HttpStatusCode.OK, """{"number":"p-1","name":"Widget"}""")
            .AnswersJson(HttpStatusCode.NotFound, "{}")
            .AnswersJson(HttpStatusCode.UnprocessableEntity, """{"code":"discontinued"}""");
        var parts = Client<AcmePartsApi>();

        var found = await parts.FindAsync("p-1", Ct);
        var none = await parts.FindAsync("p-2", Ct);
        var discontinued = await parts.FindAsync("p-3", Ct);

        Assert.Equal(new AcmePart("p-1", "Widget"), found.Value);
        Assert.Null(none.Value);
        Assert.Equal((ErrorKind.Validation, "parts.discontinued"), (discontinued.Error?.Kind, discontinued.Error?.Code));
    }

    [Fact]
    public async Task A_parts_drawing_is_read_as_the_pdf_acme_sent_and_anything_else_is_unexpected()
    {
        byte[] drawing = [.. "%PDF-1.7\n%"u8, 0xE2, 0xE3, 0xCF, 0xD3, .. "\n%%EOF\n"u8];
        _parts.AnswersBody(HttpStatusCode.OK, "application/pdf", drawing)
            .AnswersJson(HttpStatusCode.OK, """{"number":"p-1"}""");
        var parts = Client<AcmePartsApi>();

        var read = await parts.DrawingAsync("p-1", Ct);
        var json = await parts.DrawingAsync("p-1", Ct);

        Assert.Equal(drawing, read.Value);
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, json.Error?.Code);
        Assert.Equal("application/pdf", _parts.Sent[0].Header("Accept"));
    }

    /// <summary>A letter is sent once under its reference: a resend reads it back, and one Acme never received is sent again.</summary>
    [Fact]
    public async Task A_letter_is_sent_once_and_a_resend_reads_it_back_or_sends_one_acme_never_had()
    {
        _post.AnswersJson(HttpStatusCode.OK, """{"id":"l-1"}""")
            .AnswersJson(HttpStatusCode.OK, """{"id":"l-1"}""")
            .AnswersJson(HttpStatusCode.NotFound, "{}")
            .Answers(HttpStatusCode.Accepted);
        var post = Client<AcmePostApi>();

        // Sent as production sends it: from an External operation's handler, its marker kept in memory.
        using (AdapterOperation.Enter())
        {
            var sent = await post.SendAsync(new AcmeLetterRequest("ada@example.test", "Your order shipped.", "order-1:shipped"), "order-1:shipped", Ct);
            var again = await post.SendAsync(new AcmeLetterRequest("ada@example.test", "Your order shipped.", "order-1:shipped"), "order-1:shipped", Ct);
            var none = await post.FindAsync("order-2:shipped", Ct);
            var making = await post.FindAsync("order-3:shipped", Ct);

            Assert.Equal(("l-1", "l-1"), (sent.Value.Id, again.Value.Id));
            Assert.Same(Landing<AcmeLetter>.Absent, none.Value);
            // Still being made: whether it landed can't be told yet.
            Assert.Same(Landing<AcmeLetter>.Unknown, making.Value);
        }
        Assert.Equal(["POST", "GET", "GET", "GET"], _post.Sent.Select(s => s.Method.Method));
        Assert.Equal("landed", Assert.Single(_once.Marks).State);
    }
}
