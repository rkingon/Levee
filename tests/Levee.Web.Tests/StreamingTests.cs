using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// What waits on the platform is a fragment, and a fragment is rendered whole, whatever it awaits: a component marked
/// [StreamRendering], which LEVEE025 refuses in a web, still answers as one piece through LeveeResults.Fragment and
/// Fragments, never as the placeholder and an update only Blazor's script would apply.
/// </summary>
// In the sample web's collection: a second BuiltSample would run its Vite build into the same wwwroot/dist beside the first.
[Collection(SampleWeb.Name)]
public sealed class StreamingTests(BuiltSample built)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_fragment_that_awaits_is_rendered_whole_through_LeveeResults_and_Fragments()
    {
        if (built.Skipped is { } why)
        {
            Assert.Skip(why);
        }
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Production");
            web.ConfigureTestServices(services => services.AddSingleton<IStartupFilter, SlowReportEndpoint>());
        });

        var answered = await factory.CreateClient().GetStringAsync("/slow-report", Ct);
        using var scope = factory.Services.CreateScope();
        var rendered = await scope.ServiceProvider.GetRequiredService<Fragments>().RenderAsync<SlowReport>();

        foreach (var html in new[] { answered, rendered })
        {
            Assert.Contains("<p>3 notes</p>", html, StringComparison.Ordinal);
            Assert.DoesNotContain("Counting", html, StringComparison.Ordinal);
            Assert.DoesNotContain("blazor-ssr", html, StringComparison.Ordinal);
        }
    }

    private sealed class SlowReportEndpoint : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Map("/slow-report", report => report.Run(http => LeveeResults.Fragment<SlowReport>().ExecuteAsync(http)));
            next(app);
        };
    }
}

/// <summary>A report that waits on the platform before it has anything to show.</summary>
[StreamRendering]
public sealed class SlowReport : ComponentBase
{
    private int? _notes;

    protected override async Task OnInitializedAsync()
    {
        await Task.Delay(50);
        _notes = 3;
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddMarkupContent(0, _notes is { } notes ? $"<p>{notes} notes</p>" : "<p>Counting...</p>");
    }
}
