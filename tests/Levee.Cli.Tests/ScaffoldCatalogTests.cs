using Microsoft.CodeAnalysis;

namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet levee new</c> publishes its app's catalog before the app is built, so it's proved here to be exactly what the
/// app's build serves: its own sources compiled with Levee's generator, then read as <c>dotnet levee catalog</c> reads a build.
/// </summary>
public sealed class ScaffoldCatalogTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_catalog_new_publishes_is_the_one_its_build_serves(bool signIn)
    {
        var files = NewApp.Templates("Acme.Billing", global::Levee.Cli.Cli.Version, packageSource: null, new NewAppShape(Tool: signIn, SignIn: signIn));
        string[] Sources(params string[] paths) => [Generated.Usings, .. paths.Where(files.ContainsKey).Select(p => files[p])];
        using var build = new Generated();
        var levee = build.Levee();
        var framework = Generated.Framework(Generated.Runtime).ToList();
        var contracts = build.Compile("Contracts", "Acme.Billing.Contracts", [.. framework, .. levee],
            Sources("src/Acme.Billing.Contracts/Health/Ping.cs", "src/Acme.Billing.Contracts/SignIn/SignIn.cs"));
        var application = build.Compile("Application", "Acme.Billing.Application", [.. framework, .. levee, MetadataReference.CreateFromFile(contracts)],
            Sources("src/Acme.Billing.Application/Health/PingHandler.cs", "src/Acme.Billing.Application/SignIn/SignInHandlers.cs"));
        // A web host: ASP.NET's shared framework carries what Levee brings, so only Levee itself is added to it.
        var web = Path.Combine(Generated.Runtime, "..", "..", "Microsoft.AspNetCore.App", Path.GetFileName(Generated.Runtime));
        build.Compile("Host", "Acme.Billing.Host", [.. framework, .. Generated.Framework(web), levee[0], MetadataReference.CreateFromFile(contracts),
            MetadataReference.CreateFromFile(application)], Generated.Usings + " global using Microsoft.AspNetCore.Http;", files["src/Acme.Billing.Host/AccessPolicy.cs"]);

        var served = CatalogCommand.Read(build.Directory);
        // Its Test project, compiled after the Host is read: what its tests assert, as the catalog reads it from their build.
        var tests = build.Compile("PipelineTest", "Acme.Billing.PipelineTests", [.. framework, .. levee, MetadataReference.CreateFromFile(contracts), MetadataReference.CreateFromFile(application),
            MetadataReference.CreateFromFile(typeof(FactAttribute).Assembly.Location), MetadataReference.CreateFromFile(typeof(TestContext).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Assert).Assembly.Location)],
            [Generated.Usings + " global using Xunit;", .. Sources("tests/Acme.Billing.PipelineTests/Health/PingTests.cs", "tests/Acme.Billing.PipelineTests/SignIn/SignInTests.cs")[1..], """
                namespace Acme.Billing.PipelineTests;
                public sealed class PipelineFixture
                {
                    public const string Name = "Pipeline";
                    public Stand Host { get; } = new();
                    public sealed class Stand { public IServiceProvider Services => null!; }
                }
                """, """
                namespace Levee.Testing;
                public static class Outcomes { public static Levee.Error Failed<T>(Levee.Result<T> result, Levee.ErrorKind kind, string code) => null!; }
                """]);

        // Failing, the scaffold's catalog changed: add what its build serves now to NewApp.Placeholders, keeping the ones before
        // (with sign-in, NewApp.SignInCatalog, the one before it named and added to NewApp.Scaffolded).
        Assert.Equal(files["src/Acme.Billing.Host/catalog.json"],
            CatalogFile.Serialize(served with { Tested = CatalogCommand.Tested(served, CatalogCommand.Assertions(new(tests, null))) }));
    }

    [Fact]
    public void Every_catalog_a_releases_scaffold_wrote_is_known_as_a_placeholder_and_nothing_else_is()
    {
        Assert.All(NewApp.Placeholders, p => Assert.True(NewApp.Scaffolded(p("Acme.Billing"))));
        Assert.True(NewApp.Scaffolded(NewApp.SignInCatalog("Acme.Billing")));
        Assert.True(NewApp.Scaffolded(NewApp.SignInCatalog0200("Acme.Billing")));
        Assert.True(NewApp.Scaffolded(NewApp.Placeholders[0]("Acme").ReplaceLineEndings("\r\n")));
        // Each a release's own: one derived from another that no longer matches what it replaced would be a copy.
        Assert.Equal(NewApp.Placeholders.Count, NewApp.Placeholders.Select(p => p("Acme")).Distinct(StringComparer.Ordinal).Count());

        var scaffold = NewApp.Placeholders[^1]("Acme.Billing");
        Assert.False(NewApp.Scaffolded(scaffold.Replace("platform's time", "platform's clock", StringComparison.Ordinal)));
        Assert.False(NewApp.Scaffolded(scaffold.Replace("\"type\": \"Acme.Billing.Contracts.Health.Ping\"", "\"type\": \"Acme.Other.Contracts.Health.Ping\"", StringComparison.Ordinal)));
    }
}
