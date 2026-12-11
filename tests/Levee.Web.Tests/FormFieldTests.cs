using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// A post fragment's form fields, each bound to the [Parameter] of its name: a nullable value type's empty field is null,
/// and a parameter no field can carry is refused as the web maps it, never left unset without a word.
/// </summary>
public sealed class FormFieldTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WebApplication? _web;

    public async ValueTask DisposeAsync()
    {
        if (_web is not null)
        {
            await _web.DisposeAsync();
        }
    }

    private async Task<HttpClient> WebAsync(params Type[] fragments)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Levee.Web.Tests" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorComponents();
        _web = builder.Build();
        FragmentEndpoints.Map(_web, fragments);
        await _web.StartAsync(Ct);
        return _web.GetTestClient();
    }

    private static async Task<(int Status, string Body)> PostAsync(HttpClient web, params (string Name, string Value)[] fields)
    {
        // As htmx posts a form, so a refusal carries its problem.
        using var request = new HttpRequestMessage(HttpMethod.Post, "/acme/fields")
        {
            Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))),
            Headers = { { "HX-Request", "true" } },
        };
        using var posted = await web.SendAsync(request, Ct);
        return ((int)posted.StatusCode, await posted.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_nullable_field_sent_is_its_value_sent_empty_is_null_and_not_sent_is_left_as_it_was()
    {
        var web = await WebAsync(typeof(Nullables));
        var owner = Guid.NewGuid();

        var sent = await PostAsync(web, ("count", "3"), ("due", "2026-12-24"), ("owner", owner.ToString()));
        var empty = await PostAsync(web, ("count", ""), ("due", ""), ("owner", ""));
        var unsent = await PostAsync(web);

        Assert.Equal((200, $"count=3;due=2026-12-24;owner={owner};ranks="), sent);
        Assert.Equal((200, "count=null;due=null;owner=null;ranks="), empty);
        Assert.Equal((200, "count=null;due=2026-01-01;owner=null;ranks="), unsent);
    }

    [Fact]
    public async Task A_repeated_nullable_field_keeps_each_value_in_order_an_empty_one_null()
    {
        var web = await WebAsync(typeof(Nullables));

        var (status, body) = await PostAsync(web, ("ranks", "2"), ("ranks", ""), ("ranks", "1"));

        Assert.Equal(200, status);
        Assert.EndsWith("ranks=2,null,1", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("count", "three", "Int32")]
    [InlineData("ranks", "x", "Int32")]
    [InlineData("due", "christmas", "DateOnly")]
    public async Task A_nullable_field_that_doesnt_read_as_its_type_is_refused_by_its_name(string field, string value, string type)
    {
        var web = await WebAsync(typeof(Nullables));

        var (status, body) = await PostAsync(web, (field, value));

        Assert.Equal(400, status);
        using var problem = JsonDocument.Parse(body);
        Assert.Equal($"Not a {type}.", problem.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
    }

    [Fact]
    public async Task A_post_fragments_parameter_no_field_carries_is_refused_as_the_web_maps_it()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(typeof(Unmapped<int>.EnumField)));

        Assert.Contains("is a post fragment ([Fragment(\"/{tenant}/state\", Method = FragmentMethod.Post)]) whose [Parameter] State is a FormFieldTests.Status?, which no form field carries",
            refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: declare it as a type a field carries", refused.Message, StringComparison.Ordinal);
        Assert.Contains("[Parameter] public string? State { get; set; }", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_field_its_base_declares_binds_as_its_own_does()
    {
        var web = await WebAsync(typeof(Derived));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/acme/derived") { Content = new FormUrlEncodedContent([new("count", ""), new("note", "Ship it")]) };
        using var posted = await web.SendAsync(request, Ct);

        Assert.Equal("count=null;note=Ship it", await posted.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_repeated_field_no_field_carries_is_told_to_take_each_as_text()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(typeof(Unmapped<int>.States)));

        Assert.Contains("whose [Parameter] Chosen is a IReadOnlyList<FormFieldTests.Status>, which no form field carries", refused.Message, StringComparison.Ordinal);
        Assert.Contains("[Parameter] public IReadOnlyList<string> Chosen { get; set; } = [], read as what it means in LoadAsync", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rectangular_array_is_no_repeated_field_and_is_refused_as_the_web_maps_it()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(typeof(Unmapped<int>.Grid)));

        Assert.Contains("whose [Parameter] Cells is a Int32?[,], which no form field carries", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_parameter_of_a_type_nested_in_a_generic_one_is_refused_naming_it()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(typeof(Unmapped<int>.Walked)));

        Assert.Contains("whose [Parameter] At is a List<Int32>.Enumerator, which no form field carries", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_route_still_carries_no_nullable_value_and_a_get_fragment_takes_no_field()
    {
        var route = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync(typeof(Unmapped<int>.NullableRoute)));

        Assert.Contains("whose route names {count}, but the component is a Int32?, which a route can't carry", route.Message, StringComparison.Ordinal);
        await WebAsync(typeof(Shell));
    }

    [Fragment("/{tenant}/fields", Method = FragmentMethod.Post)]
    private sealed class Nullables : ComponentBase
    {
        [Parameter] public string Tenant { get; set; } = "";

        [Parameter] public int? Count { get; set; }

        [Parameter] public DateOnly? Due { get; set; } = new DateOnly(2026, 1, 1);

        [Parameter] public Guid? Owner { get; set; }

        [Parameter] public IReadOnlyList<int?> Ranks { get; set; } = [];

        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            builder.AddMarkupContent(0, string.Create(CultureInfo.InvariantCulture,
                $"count={Count?.ToString(CultureInfo.InvariantCulture) ?? "null"};due={Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "null"};owner={Owner?.ToString() ?? "null"};ranks={string.Join(",", Ranks.Select(r => r?.ToString(CultureInfo.InvariantCulture) ?? "null"))}"));
    }

    private abstract class Counted : ComponentBase
    {
        [Parameter] public int? Count { get; set; } = 7;
    }

    [Fragment("/{tenant}/derived", Method = FragmentMethod.Post)]
    private sealed class Derived : Counted
    {
        [Parameter] public string Tenant { get; set; } = "";

        [Parameter] public string? Note { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            builder.AddMarkupContent(0, $"count={Count?.ToString(CultureInfo.InvariantCulture) ?? "null"};note={Note}");
    }

    /// <summary>A GET fragment's other parameters are the caller's to give, never a form's.</summary>
    [Fragment("/{tenant}/shell")]
    private sealed class Shell : ComponentBase
    {
        [Parameter] public string Tenant { get; set; } = "";

        [Parameter] public RenderFragment? ChildContent { get; set; }
    }

    public enum Status
    {
        Open,
        Closed,
    }

    /// <summary>Fragments the web refuses: inside a generic class, so no test that maps this assembly's fragments maps them.</summary>
    private static class Unmapped<T>
    {
        [Fragment("/{tenant}/state", Method = FragmentMethod.Post)]
        public sealed class EnumField : ComponentBase
        {
            [Parameter] public string Tenant { get; set; } = "";

            [Parameter] public Status? State { get; set; }
        }

        [Fragment("/{tenant}/states", Method = FragmentMethod.Post)]
        public sealed class States : ComponentBase
        {
            [Parameter] public string Tenant { get; set; } = "";

            [Parameter] public IReadOnlyList<Status> Chosen { get; set; } = [];
        }

        [Fragment("/{tenant}/grid", Method = FragmentMethod.Post)]
        public sealed class Grid : ComponentBase
        {
            [Parameter] public string Tenant { get; set; } = "";

            [Parameter] public int?[,] Cells { get; set; } = new int?[0, 0];
        }

        [Fragment("/{tenant}/walked", Method = FragmentMethod.Post)]
        public sealed class Walked : ComponentBase
        {
            [Parameter] public string Tenant { get; set; } = "";

            [Parameter] public List<int>.Enumerator At { get; set; }
        }

        [Fragment("/{tenant}/count/{count}")]
        public sealed class NullableRoute : ComponentBase
        {
            [Parameter] public string Tenant { get; set; } = "";

            [Parameter] public int? Count { get; set; }
        }
    }
}
