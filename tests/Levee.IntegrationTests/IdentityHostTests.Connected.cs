extern alias cli;

using cli::Levee.Cli;
using Microsoft.AspNetCore.TestHost;

namespace Levee.IntegrationTests;

/// <summary><c>dotnet levee connect</c> against a platform that signs its own clients in: the client's token had there, and its catalog read with it.</summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task Another_platform_connects_as_the_client_it_was_issued_and_takes_what_that_client_was_granted()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        await OwnerOfAsync(db, "acme");
        const string secret = "a-secret/of:the+platforms-own-0123456789 %";
        Assert.True(await AdoptAsync(db, "acme:live", Guid.CreateVersion7(), "billing-sync", secret, ["integration"]));
        var consumer = Directory.CreateTempSubdirectory("levee-connected-");
        try
        {
            var adapters = consumer.CreateSubdirectory("src/App.Adapters").FullName;
            await File.WriteAllTextAsync(Path.Combine(consumer.FullName, "App.slnx"), """<Solution><Project Path="src/App.Adapters/App.Adapters.csproj" /></Solution>""", Ct);
            await File.WriteAllTextAsync(Path.Combine(adapters, "App.Adapters.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <LeveeRole>Adapter</LeveeRole>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Levee" Version="9.9.9" />
                  </ItemGroup>
                </Project>

                """, Ct);
            using var wire = app.GetTestServer().CreateHandler();
            using var said = new StringWriter();
            string at;
            using (var http = Client(app))
            {
                at = new Uri(http.BaseAddress!, "ops").AbsoluteUri;
            }

            var code = await Connect.RunAsync(Args.Parse(["Billing", "--url", at]), consumer.FullName, said, Ct, wire,
                name => name switch { "Billing__ClientId" => "billing-sync", "Billing__ClientSecret" => secret, _ => null });

            Assert.True(code == 0, said.ToString());
            var catalog = Path.Combine(adapters, "Billing", "Billing.catalog.json");
            var taken = CatalogFile.Parse(await File.ReadAllTextAsync(catalog, Ct), catalog).Operations;
            Assert.All(taken, o => Assert.Equal("integration", o.Access));
            Assert.NotEmpty(taken);
        }
        finally
        {
            consumer.Delete(recursive: true);
        }
    }
}
