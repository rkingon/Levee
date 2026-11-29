using System.Text.Json;
using Levee.AspNetCore;
using Levee.Client;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>The page and element a web's call came from: checked as it's set, sent as one header, kept on the call's event.</summary>
public sealed class UiTests : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly Store _store = new();
    private readonly ObservedBuffer _buffer = new("test", 100);

    public UiTests()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(_store)
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddSingleton(new ObservedEvents([_buffer], null))
            .AddLeveeOperations(builder.Configuration);
        _app = builder.Build();
        _app.MapLeveeOperations(_ => new Member("ada", "acme"));
        _app.StartAsync().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LeveeClient Client() =>
        new(new HttpClient(_app.GetTestServer().CreateHandler()) { BaseAddress = new Uri("http://platform") }, LeveeComposition.Catalog,
            new LeveeClientOptions { RetryDelay = TimeSpan.Zero });

    private List<ProductEvent> Observed()
    {
        var seen = new List<ProductEvent>();
        while (_buffer.Reader.TryRead(out var each))
        {
            seen.Add(each);
        }
        return seen;
    }

    [Theory]
    [InlineData("/orders/{id}")]
    [InlineData("/orders/{id:guid}/lines/{line?}")]
    [InlineData("{controller=Home}/{action=Index}/{id?}")]
    [InlineData("/files/{**path}")]
    [InlineData("/")]
    public void A_route_template_is_a_route(string route) => Assert.True(UiFacts.IsRoute(route));

    [Theory]
    [InlineData("")]
    [InlineData("/orders/42?tab=lines")]
    [InlineData("/search?q=ada")]
    [InlineData("/orders/42#lines")]
    [InlineData("/caf%C3%A9")]
    [InlineData("/two words")]
    [InlineData("/café")]
    [InlineData("/orders/{id")]
    [InlineData("/orders/id}")]
    [InlineData("/line\nbreak")]
    public void A_path_a_query_or_free_text_isnt(string route) => Assert.False(UiFacts.IsRoute(route));

    [Fact]
    public void Each_fact_is_bounded()
    {
        Assert.True(UiFacts.IsRoute("/" + new string('a', UiFacts.MaxRoute - 1)));
        Assert.False(UiFacts.IsRoute("/" + new string('a', UiFacts.MaxRoute)));
        Assert.True(UiFacts.IsTrigger(new string('a', UiFacts.MaxTrigger)));
        Assert.False(UiFacts.IsTrigger(new string('a', UiFacts.MaxTrigger + 1)));
        Assert.Null(UiFacts.Read("{\"route\":\"/\",\"pad\":\"" + new string('a', UiFacts.MaxLength) + "\"}"));
    }

    [Theory]
    [InlineData("save", true)]
    [InlineData("items[0].qty", true)]
    [InlineData("order-line_2:total", true)]
    [InlineData("", false)]
    [InlineData("ada@example.com", false)]
    [InlineData("hello world", false)]
    [InlineData("<script>", false)]
    public void A_trigger_is_a_markup_name(string trigger, bool name) => Assert.Equal(name, UiFacts.IsTrigger(trigger));

    [Theory]
    [InlineData("Acme.Admin", true)]
    [InlineData("acme-site_2", true)]
    [InlineData("", false)]
    [InlineData("Acme Admin", false)]
    [InlineData("ada@example.com", false)]
    [InlineData("items[0]", false)]
    public void A_web_is_an_applications_name(string web, bool name) => Assert.Equal(name, UiFacts.IsWeb(web));

    [Fact]
    public void A_web_is_bounded_as_a_trigger_is()
    {
        Assert.True(UiFacts.IsWeb(new string('a', UiFacts.MaxTrigger)));
        Assert.False(UiFacts.IsWeb(new string('a', UiFacts.MaxTrigger + 1)));
    }

    [Fact]
    public void A_route_that_isnt_one_drops_the_whole_and_a_trigger_or_web_that_isnt_a_name_drops_that_one()
    {
        Assert.Null(UiFacts.Of("/orders/42?tab=1", "save", "save", "Acme.Site"));
        Assert.Null(UiFacts.Of(null, "save", "save", "Acme.Site"));
        Assert.Equal(new ProductEventUi("/orders/{id}", null, "save", "Acme.Site"), UiFacts.Of("/orders/{id}", "a b", "save", "Acme.Site"));
        Assert.Equal(new ProductEventUi("/orders/{id}", "save", null, null), UiFacts.Of("/orders/{id}", "save", null, "Acme Site"));
        Assert.Equal(new ProductEventUi("/x", null, "save", null), UiFacts.Read("""{"route":"/x","trigger_id":"ada@example.com","trigger_name":"save","web":"<b>"}"""));
    }

    [Fact]
    public void What_its_written_as_reads_back_and_is_ascii_alone()
    {
        var ui = new ProductEventUi("/orders/{id}", "save-order", "items[0].qty", "Acme.Admin");
        var written = UiFacts.Write(ui);

        Assert.Equal("""{"route":"/orders/{id}","trigger_id":"save-order","trigger_name":"items[0].qty","web":"Acme.Admin"}""", written);
        Assert.Equal(ui, UiFacts.Read(written));
        Assert.Equal(new ProductEventUi("/", null, null, null), UiFacts.Read(UiFacts.Write(new ProductEventUi("/", null, null, null))));
    }

    [Fact]
    public void What_a_client_before_the_web_member_wrote_reads_with_no_web() =>
        Assert.Equal(new ProductEventUi("/x", "a", null, null), UiFacts.Read("""{"route":"/x","trigger_id":"a"}"""));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/orders/{id}")]
    [InlineData("not json")]
    [InlineData("[\"/orders\"]")]
    [InlineData("{\"route\":42}")]
    [InlineData("{\"trigger_id\":\"save\"}")]
    [InlineData("{\"route\":\"/x\",\"more\":{\"deep\":{}}}")]
    [InlineData("{\"route\":\"/orders/42?tab=1\"}")]
    public void What_isnt_the_object_it_writes_reads_as_nothing(string? text) => Assert.Null(UiFacts.Read(text));

    [Fact]
    public void A_member_it_doesnt_know_is_ignored_so_a_later_clients_is_too() =>
        Assert.Equal(new ProductEventUi("/x", "a", null, "Admin"), UiFacts.Read("""{"route":"/x","trigger_id":"a","web":"Admin","tab":"later"}"""));

    [Fact]
    public async Task What_a_web_sets_holds_for_its_flow_until_its_disposed()
    {
        Assert.Null(UiOrigin.Header);
        using (UiOrigin.Use("Acme.Site", "/orders/{id}", "save", null))
        {
            await Task.Yield();
            Assert.Equal(new ProductEventUi("/orders/{id}", "save", null, "Acme.Site"), UiFacts.Read(UiOrigin.Header));
            using (UiOrigin.Use("Acme.Site", "/orders/42?x=1", null, null))
            {
                Assert.Null(UiOrigin.Header);
            }
            Assert.NotNull(UiOrigin.Header);
            // Another flow started from here sees it; one started elsewhere doesn't.
            Assert.NotNull(await Task.Run(() => UiOrigin.Header, Ct));
        }
        Assert.Null(UiOrigin.Header);
    }

    [Fact]
    public async Task A_call_from_a_page_carries_its_page_and_element_onto_its_event_and_its_audit_record()
    {
        var client = Client();
        using (UiOrigin.Use("Acme.Site", "/notes/{id}", "save", "note[text]"))
        {
            Assert.True((await client.SendAsync(new Echo("hi"), Ct)).IsSuccess);
            Assert.True((await client.SendAsync(new Remember("acme", "x", "1234"), Ct)).IsSuccess);
        }
        Assert.True((await client.SendAsync(new Echo("bye"), Ct)).IsSuccess);

        var ui = new ProductEventUi("/notes/{id}", "save", "note[text]", "Acme.Site");
        var observed = Observed();
        Assert.Equal(ui, observed.Single(e => e.Input!.Value.GetProperty("text").GetString() == "hi").Ui);
        Assert.Null(observed.Single(e => e.Input!.Value.GetProperty("text").GetString() == "bye").Ui);
        var audited = Assert.Single(_store.Audited);
        Assert.Equal(ui, audited.Http!.Ui);
        using var facts = JsonDocument.Parse(audited.Facts());
        Assert.Equal("/notes/{id}", facts.RootElement.GetProperty("ui").GetProperty("route").GetString());
        Assert.Equal("Acme.Site", facts.RootElement.GetProperty("ui").GetProperty("web").GetString());
        // Its own member, so the http column keeps the request alone.
        Assert.False(facts.RootElement.GetProperty("http").TryGetProperty("ui", out _));
    }

    [Fact]
    public async Task A_stream_opened_from_a_page_carries_it_on_its_opening()
    {
        var client = Client();
        using (UiOrigin.Use("Acme.Site", "/live", "watch", null))
        {
            await using var ticks = (await client.SubscribeAsync(new Ticks(1), Ct)).Value;
            await foreach (var _ in ticks.WithCancellation(Ct))
            {
            }
        }

        var opened = Assert.Single(Observed(), e => e.Kind == "subscription.open");
        Assert.Equal(new ProductEventUi("/live", "watch", null, "Acme.Site"), opened.Ui);
    }

    [Theory]
    [InlineData("{\"route\":\"/orders/42?card=4242424242424242\"}")]
    [InlineData("{not json")]
    [InlineData("/orders/{id}")]
    public async Task A_malformed_header_is_dropped_never_the_calls_failure(string header)
    {
        using var http = _app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/ops/probe.echo", UriKind.Relative))
        {
            Content = new StringContent("""{"text":"hi"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(UiFacts.Header, header);

        using var answered = await http.SendAsync(request, Ct);

        Assert.True(answered.IsSuccessStatusCode);
        Assert.Null(Assert.Single(Observed()).Ui);
    }

    [Fact]
    public async Task A_header_sent_twice_is_neither()
    {
        using var http = _app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/ops/probe.echo", UriKind.Relative))
        {
            Content = new StringContent("""{"text":"hi"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(UiFacts.Header, ["""{"route":"/a"}""", """{"route":"/b"}"""]);

        using var answered = await http.SendAsync(request, Ct);

        Assert.True(answered.IsSuccessStatusCode);
        Assert.Null(Assert.Single(Observed()).Ui);
    }
}
