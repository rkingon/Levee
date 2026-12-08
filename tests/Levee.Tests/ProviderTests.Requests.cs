using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public sealed partial class ProviderTests
{
    [Fact]
    public async Task An_action_sends_under_the_base_address_in_the_vendors_naming_with_its_key_and_reads_its_record()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null,"added_later":true}""");

        var order = await Charging(() => Vendor().OrderAsync(Ordered, "k1", Ct));

        Assert.Equal(new Order("o-1", "ada@example.com", null), order.Value);
        var sent = Assert.Single(_transport.Sent);
        Assert.Equal((HttpMethod.Post, "https://vendor.test/v1/orders", KeyIn("acme", "k1")), (sent.Method, sent.Uri.ToString(), sent.Key));
        Assert.Equal("""{"part_number":"p-1","quantity":2,"email":"ada@example.com","card_number":"4242424242424242"}""", sent.Body);
    }

    [Fact]
    public async Task A_keyed_action_sends_its_key_in_the_header_it_names()
    {
        _transport.Then(HttpStatusCode.NoContent);

        await Charging(() => Vendor().PayAsync("pay-7", Ct));

        var sent = Assert.Single(_transport.Sent);
        Assert.Equal((KeyIn("acme", "pay-7"), null), (sent.PayKey, sent.Key));
    }

    [Fact]
    public async Task A_keyed_action_sent_without_its_key_or_another_with_a_key_is_refused_before_anything_is_sent()
    {
        var vendor = Vendor();

        var unkeyed = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.UnkeyedAsync(Ordered, Ct)));
        var needless = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.NeedlessAsync(Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("vendor unkeyed is held to its key, and was sent with none", unkeyed.Message, StringComparison.Ordinal);
        Assert.Contains("vendor needless acts Reads, and was sent with an idempotency key", needless.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The key is held at the last handler, on every attempt, to the one value it was taken with: a handler that rewrites it
    /// would make each attempt a new act at the vendor.
    /// </summary>
    [Fact]
    public async Task A_key_a_handler_changes_before_it_leaves_is_a_bug_and_never_sent()
    {
        var vendor = Vendor(client: c => c.AddHttpMessageHandler(() => new Rekey()));

        var rekeyed = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.PayAsync("pay-7", Ct)));

        Assert.Empty(_transport.Sent);
        Assert.Contains("vendor pay's idempotency key, in X-Pay-Key, was changed by a handler", rekeyed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_path_and_its_query_are_escaped_under_the_base_address()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"a/b","price":1.5}""");

        var quote = await Vendor().LookupAsync("a/b", Ct);

        Assert.Equal(new Quote("a/b", 1.5m), quote.Value);
        Assert.Equal("https://vendor.test/v1/parts/a%2Fb?currency=usd%20%26%20eur", Assert.Single(_transport.Sent).Uri.AbsoluteUri);
    }

    [Fact]
    public async Task A_form_is_sent_form_encoded_in_the_vendors_naming_a_null_member_left_out()
    {
        string? type = null;
        _transport.Then((request, _) =>
        {
            type = request.Content!.Headers.ContentType!.MediaType;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"value":"tok_1"}""", Encoding.UTF8, "application/json") });
        });

        var token = await Vendor().ExchangeAsync(new TokenForm("client_credentials", "client one", "s&cret=1+2", Plan: Plan.Premium), Ct);

        Assert.Equal("tok_1", token.Value!.Value);
        var sent = Assert.Single(_transport.Sent);
        Assert.Equal((HttpMethod.Post, "https://vendor.test/v1/oauth/token", "application/x-www-form-urlencoded"), (sent.Method, sent.Uri.ToString(), type));
        Assert.Equal("grant_type=client_credentials&client_id=client+one&client_secret=s%26cret%3D1%2B2&plan=premium", sent.Body);
    }

    [Fact]
    public async Task A_form_with_a_member_that_isnt_one_value_is_refused_before_anything_is_sent()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor().NestedFormAsync(Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("NestedForm is sent as a vendor's form, and its member Scopes isn't one value", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A form's secret is held as an Authorization header is: nothing a body holds reaches a log or a span, at any level.</summary>
    [Fact]
    public async Task A_forms_secret_reaches_no_log_or_span()
    {
        using var heard = Traced.Start();
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.BadRequest, """{"error":"invalid_client"}""");

        await Vendor().ExchangeAsync(new TokenForm("client_credentials", "client-mark", "secret-mark"), Ct);

        Assert.Equal(2, _transport.Sent.Count);
        Assert.NotEmpty(_logs.Entries);
        var call = Assert.Single(heard.Spans, s => s.DisplayName == "vendor token.exchange");
        var told = _logs.Written.Concat(call.TagObjects.Select(t => $"{t.Key}={t.Value}"))
            .Concat(call.Events.SelectMany(e => e.Tags.Select(t => $"{t.Key}={t.Value}")));
        foreach (var mark in new[] { "secret-mark", "client-mark", "client_credentials" })
        {
            Assert.All(told, w => Assert.DoesNotContain(mark, w, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_send_in_a_local_function_is_the_action_its_written_in()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor().LaterAsync(Ct);

        Assert.True(quote.IsSuccess);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_send_from_a_method_that_isnt_an_action_is_a_bug()
    {
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor().UndeclaredAsync(Ct));

        Assert.Contains("UndeclaredAsync", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public void An_absolute_path_is_refused_as_the_request_is_made() =>
        Assert.Throws<ArgumentException>(() => ProviderRequest.Get("https://evil.test/x"));

    /// <summary>
    /// Over a real socket and .NET's own primary handlers, which would follow it: a 308 to another origin (localhost, where the
    /// base is 127.0.0.1) would carry the key header and the body there.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_redirect_is_never_followed_so_the_key_and_body_go_nowhere_else(bool sockets)
    {
        var stolen = new ConcurrentQueue<string>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var vendorSite = builder.Build();
        vendorSite.MapPost("/v1/orders", (HttpContext http) =>
            Results.Redirect($"http://localhost:{http.Connection.LocalPort}/elsewhere", permanent: true, preserveMethod: true));
        vendorSite.MapPost("/elsewhere", async (HttpContext http) =>
        {
            stolen.Enqueue($"{http.Request.Headers["X-Api-Key"]} {await new StreamReader(http.Request.Body).ReadToEndAsync()}");
            return Results.Ok();
        });
        await vendorSite.StartAsync(Ct);
        var services = new ServiceCollection().AddLogging().AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        var registered = services.AddLeveeProvider<Vendor>(http => http.BaseAddress = new Uri($"{vendorSite.Urls.Single()}/v1/"))
            .AddHttpMessageHandler(() => new ApiKey());
        if (sockets)
        {
            registered.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler());
        }
        await using var provider = services.BuildServiceProvider();

        var order = await Charging(() => provider.GetRequiredService<Vendor>().OrderAsync(Ordered, "k1", Ct));

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, order.Error!.Code);
        Assert.Empty(stolen);
        await vendorSite.StopAsync(Ct);
    }

    [Theory]
    [InlineData("//evil.test/x")]
    [InlineData(" //evil.test/x")]
    [InlineData("\t//evil.test/x")]
    [InlineData("\\\\evil.test\\x")]
    public async Task A_path_that_resolves_to_another_origin_is_never_sent_nor_authenticated(string path)
    {
        var auth = new Auth();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(client: c => c.AddHttpMessageHandler(() => auth)).FetchAsync(path, Ct));

        Assert.Empty(_transport.Sent);
        Assert.Equal(0, auth.Attempts);
    }

    [Fact]
    public void A_typed_client_is_registered_once_naming_its_provider_and_each_action_once()
    {
        var unnamed = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Unnamed>(_ => { }));
        var overloaded = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Overloaded>(_ => { }));
        var headed = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<HeadedRead>(_ => { }));
        var services = new ServiceCollection();
        services.AddLeveeProvider<Vendor>(_ => { });
        var twice = Assert.Throws<InvalidOperationException>(() => services.AddLeveeProvider<Vendor>(_ => { }));

        Assert.Contains("[Provider(", unnamed.Message, StringComparison.Ordinal);
        Assert.Contains("GoAsync", overloaded.Message, StringComparison.Ordinal);
        Assert.Contains("HeadedRead.ReadAsync acts Reads and names where a key goes, KeyHeader = \"X-Key\"", headed.Message, StringComparison.Ordinal);
        Assert.Contains("twice", twice.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// What changes the vendor's state, however harmless its repeat (a delete by id) or held by its key (an order), is sent only
    /// from an operation declaring it acts outside the platform; what reads is sent from anywhere.
    /// </summary>
    [Theory]
    [InlineData("order")]
    [InlineData("forget")]
    public async Task An_action_that_changes_the_vendors_state_is_sent_only_from_an_operation_that_declares_it_acts_outside_the_platform(string action)
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");
        var vendor = Vendor();
        Task Send() => action == "order" ? vendor.OrderAsync(Ordered, "k1", Ct) : vendor.ForgetAsync("o-1", Ct);

        var outside = await Assert.ThrowsAsync<InvalidOperationException>(Send);
        InvalidOperationException read, write;
        using (AmbientOperation.Enter(Running("probe.echo")))
        {
            read = await Assert.ThrowsAsync<InvalidOperationException>(Send);
        }
        using (AmbientOperation.Enter(Running("probe.remember")))
        {
            write = await Assert.ThrowsAsync<InvalidOperationException>(Send);
        }
        Assert.Empty(_transport.Sent);
        await Charging(async () =>
        {
            await Send();
            return Unit.Value;
        });

        Assert.Contains("is sent outside any operation's handler", outside.Message, StringComparison.Ordinal);
        Assert.Contains("probe.echo doesn't declare Effects.External", read.Message, StringComparison.Ordinal);
        Assert.Contains("probe.remember doesn't declare Effects.External", write.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task An_action_that_reads_is_sent_from_anywhere()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor();

        var outside = await vendor.LookupAsync("p", Ct);
        Result<Quote> read;
        using (AmbientOperation.Enter(Running("probe.echo")))
        {
            read = await vendor.LookupAsync("p", Ct);
        }

        Assert.True(outside.IsSuccess);
        Assert.True(read.IsSuccess);
    }

    [Fact]
    public async Task An_admission_runs_as_no_operation_so_a_keyed_action_is_refused_there()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s =>
        {
            s.AddLogging();
            s.AddLeveeProvider<Vendor>(http => http.BaseAddress = new Uri("https://vendor.test/v1/")).ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddScoped<IAdmission, Ordering>();
        }).GetRequiredService<Dispatcher>();

        var charged = await dispatcher.SendAsync(new Charge("acme", "r-1"), new Member("ada", "acme"), Ct);

        Assert.Equal(ErrorKind.Internal, charged.Error!.Kind);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_handler_that_points_a_request_elsewhere_never_sends_it()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(client: c => c.AddHttpMessageHandler(() => new Reroute())).LookupAsync("p", Ct));

        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_body_that_isnt_a_record_class_of_the_vendors_is_refused_before_anything_is_sent()
    {
        var vendor = Vendor();

        var raw = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.RawAsync(Ct));
        var note = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.NoteAsync(Ct));
        var bag = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.BagAsync(Ct));
        var point = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PointAsync(Ct));
        var parts = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PartsAsync(Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("Parts is sent or read as a vendor's body", parts.Message, StringComparison.Ordinal);
        Assert.Contains("JsonElement is sent or read as a vendor's body: a vendor's body is one of its records", raw.Message, StringComparison.Ordinal);
        Assert.Contains("String is sent or read as a vendor's body", note.Message, StringComparison.Ordinal);
        Assert.Contains("Bag is sent or read as a vendor's body", bag.Message, StringComparison.Ordinal);
        Assert.Contains("Point is sent or read as a vendor's body", point.Message, StringComparison.Ordinal);
    }
}
