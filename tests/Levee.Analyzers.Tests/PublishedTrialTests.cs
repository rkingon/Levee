using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>What the alpha.3.1 published trial found, held to.</summary>
public sealed class PublishedTrialTests
{
    [Theory]
    [InlineData("public static class LinkPage { public static Principal Caller() => new AnonymousPrincipal(); }", true)]
    [InlineData("public static class LinkPage { public static Principal Caller(string token) => new SystemPrincipal(\"status/\" + token); }", true)]
    [InlineData("public sealed class LinkPage(Principal caller) { public string Who => caller.Subject; }", true)]
    [InlineData("public sealed class LinkPage { private System.Lazy<Principal>? _caller; public string? Who => _caller?.Value.Subject; }", true)]
    // The hook the Host or Composition supplies, kept by a route's class and asked per request.
    [InlineData("public sealed class LinkPage(System.Func<object, System.Threading.Tasks.ValueTask<Principal>> caller) { public string Who => caller(new()).Result.Subject; }", false)]
    [InlineData("public static class LinkPage { public static string Who(System.Func<System.Threading.Tasks.ValueTask<Principal>> caller) => caller().Result.Subject; }", false)]
    [InlineData("public sealed record LinkPrincipal(string Order) : Principal(\"link/\" + Order);", false)]
    public async Task A_Projection_takes_its_callers_principal_from_where_the_app_composes(string code, bool refused)
    {
        var output = await Probe.CompileAsync("Projection", "using Levee;\n" + code, "App.Projection", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE021"));
        if (refused)
        {
            var message = output.Errors.First(e => e.Id == "LEVEE021").GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("Func<HttpContext, ValueTask<Principal>> caller", message, StringComparison.Ordinal);
            Assert.Contains("LinkPrincipal", message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Projection", "public static class Program { public static void Main() { } }", false)]
    [InlineData("Projection", "public static class Program { public static void Main() => App.Composition.Wiring.AddApp(); }", false)]
    [InlineData("Projection", "public static class Program { public static void Main() => App.Referenced.LinkPage.MapLinkPage(); }", true)]
    [InlineData("Projection", "public static class Program { public static void Main() { } private static System.Type Page => typeof(App.Referenced.LinkPage); }", true)]
    [InlineData("Projection", "public static class Program { public static void Main() { var page = App.Composition.Wiring.Page(); } }", true)]
    [InlineData("Projection", "public static class Program { public static async System.Threading.Tasks.Task Main() { var page = await App.Composition.Wiring.PageAsync(); } }", true)]
    [InlineData("Projection", "public static class Program { public static void Main() { var pages = App.Composition.Wiring.Pages(); } }", true)]
    [InlineData("Client", "public static class Program { public static void Main() => App.Composition.Wiring.AddApp(); }", false)]
    [InlineData("Client", "public static class Program { public static void Main() => App.Referenced.LinkPage.MapLinkPage(); }", true)]
    public async Task A_Tool_registers_from_a_Composition_that_maps_what_it_may_not_use(string carried, string code, bool refused)
    {
        var referenced = await Probe.CompileAsync(carried, """
            namespace App.Referenced;
            public sealed class LinkPage { public static void MapLinkPage() { } }
            """, "App.Referenced", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);
        var composition = await Probe.CompileAsync("Composition", """
            namespace App.Composition;
            public static class Wiring
            {
                public static void AddApp() { }
                public static void MapApp() => App.Referenced.LinkPage.MapLinkPage();
                public static App.Referenced.LinkPage Page() => new();
                public static System.Threading.Tasks.Task<App.Referenced.LinkPage> PageAsync() => System.Threading.Tasks.Task.FromResult(new App.Referenced.LinkPage());
                public static System.Collections.Generic.List<App.Referenced.LinkPage> Pages() => [];
            }
            """, "App.Composition", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, referenced.Reference());

        var output = await Probe.CompileAsync(new Probe.Settings("Tool", Exe: true), code, "App.Tool",
            GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, composition.Reference(), referenced.Reference());

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE002"));
        if (refused)
        {
            var message = output.Errors.First(e => e.Id == "LEVEE002").GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains($"App.Referenced's, a {carried} project, which a Tool may not use", message, StringComparison.Ordinal);
            Assert.Contains("call only the Composition's registration, its extension on IServiceCollection (services.<YourRegistration>())", message, StringComparison.Ordinal);
        }
    }
}
