using Microsoft.CodeAnalysis;

namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet levee new</c> publishes its app's catalog before the app is built, so it's proved here to be exactly what the
/// app's build serves: its own sources compiled with Levee's generator, then read as <c>dotnet levee catalog</c> reads a build.
/// </summary>
public sealed class ScaffoldCatalogTests
{
    [Fact]
    public void The_catalog_new_publishes_is_the_one_its_build_serves()
    {
        var files = NewApp.Templates("Acme.Billing", global::Levee.Cli.Cli.Version, packageSource: null);
        using var build = new Generated();
        var levee = build.Levee();
        var framework = Generated.Framework(Generated.Runtime).ToList();
        var contracts = build.Compile("Contracts", "Acme.Billing.Contracts", [.. framework, .. levee], Generated.Usings, files["src/Acme.Billing.Contracts/Health/Ping.cs"]);
        var application = build.Compile("Application", "Acme.Billing.Application", [.. framework, .. levee, MetadataReference.CreateFromFile(contracts)],
            Generated.Usings, files["src/Acme.Billing.Application/Health/PingHandler.cs"]);
        // A web host: ASP.NET's shared framework carries what Levee brings, so only Levee itself is added to it.
        var web = Path.Combine(Generated.Runtime, "..", "..", "Microsoft.AspNetCore.App", Path.GetFileName(Generated.Runtime));
        build.Compile("Host", "Acme.Billing.Host", [.. framework, .. Generated.Framework(web), levee[0], MetadataReference.CreateFromFile(contracts),
            MetadataReference.CreateFromFile(application)], Generated.Usings + " global using Microsoft.AspNetCore.Http;", files["src/Acme.Billing.Host/AccessPolicy.cs"]);

        Assert.Equal(files["src/Acme.Billing.Host/catalog.json"], CatalogFile.Serialize(CatalogCommand.Read(build.Directory)));
    }
}
