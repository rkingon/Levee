using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Levee.Web.Tests;

public sealed partial class SignInTests
{
    [Fact]
    public async Task A_guest_starting_form_carries_a_key_of_its_own_each_time_its_page_renders()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);

        var keys = new List<string>();
        for (var page = 0; page < 2; page++)
        {
            var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<GuestKey>(ParameterView.Empty)).ToHtmlString());
            keys.Add(Regex.Match(html, "<input type=\"hidden\" name=\"idempotency-key\" value=\"([0-9a-f-]{36})\"").Groups[1].Value);
        }

        Assert.All(keys, k => Assert.NotEmpty(k));
        Assert.NotEqual(keys[0], keys[1]);
    }
}
