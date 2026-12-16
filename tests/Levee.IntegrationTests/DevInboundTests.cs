extern alias cli;

using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using cli::Levee.Cli;

namespace Levee.IntegrationTests;

/// <summary>
/// <c>dotnet levee dev inbound</c> as the tool runs it: the checkout's collector takes the replay, proves the Host holds the
/// run's token, and sends it to the Host's own route, which the inbound module's Host side maps; the route signs it for its
/// connection with a scheme the source's verifier accepts, and the module keeps and processes it as a vendor's.
/// </summary>
public sealed class DevInboundTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_replay_through_the_collector_is_signed_by_the_Hosts_route_kept_and_processed_by_the_module()
    {
        var root = Directory.CreateTempSubdirectory("levee-dev-inbound-");
        var keys = Directory.CreateTempSubdirectory("levee-dev-inbound-keys");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "app.slnx"), "<Solution />", Ct);
            var run = new DevRun(root.FullName);
            await using var collector = await DevCollector.StartAsync(root.FullName, run, Ct);
            DevDiscovery.Publish(root.FullName, new DevCollectorFile(collector.Url.ToString(), collector.BrowserOrigin, collector.Token, DevProcess.Current));

            var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
            var tenant = $"t{Guid.CreateVersion7():N}";
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            // The suite's catalog holds handlers other tests compose the services of: Development's validation of every one isn't this test's.
            builder.Host.UseServiceProviderFactory(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = false, ValidateScopes = true }));
            builder.Configuration["Sample:BannedWords"] = "none";
            builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
            builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddDataProtection().PersistKeysToFileSystem(keys).SetApplicationName("levee-dev-inbound-tests");
            builder.Services.AddLeveeOxbow(postgres.JobsSource, o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 })
                .AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            // As dev hands a Host it runs the collector's address and the Host's own credential.
            var launch = Guid.CreateVersion7().ToString("N");
            builder.Services.AddSingleton(new DevHandoff(collector.Url, DevCollector.HostCredential(collector.Token, launch, "src/Api/Api.csproj")));
            builder.Services.AddLeveeInbound<NoteSource, InboundNote>("notes", o => o.Connect = (_, connection, _) =>
                ValueTask.FromResult<InboundConnection?>(new InboundConnection(new Member($"{connection}@{tenant}", tenant), InboundBinding.InScope(connection, tenant),
                    new InboundMaterial(key))));
            await using var app = builder.Build();
            app.MapLeveeWebhook<NoteSource>("/webhooks/notes/{connection}");
            await app.StartAsync(Ct);
            var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            run.Add(new DevLaunch(launch, DevProcess.Current,
                [new DevRunnable("Api", "src/Api/Api.csproj", Web: false, Listens: true, SignsIn: false, Development: true, Url: url)], OwnCredentials: true));
            var note = Guid.CreateVersion7();
            var payload = Path.Combine(root.FullName, "note.json");
            await File.WriteAllTextAsync(payload, System.Text.Json.JsonSerializer.Serialize(new InboundNote(note.ToString(), tenant, "replayed"),
                System.Text.Json.JsonSerializerOptions.Web), Ct);
            using var output = new StringWriter();
            using var error = new StringWriter();

            var code = await cli::Levee.Cli.Cli.RunAsync(["dev", "inbound", "/webhooks/notes/c1", "--file", payload], output, error, root.FullName, ct: Ct);

            Assert.True(code == 0, $"{output}{error}");
            Assert.Contains("(NoteSource, signed as Standard Webhooks) answered 200", output.ToString(), StringComparison.Ordinal);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            var text = "";
            while (text != "replayed" && DateTime.UtcNow < deadline)
            {
                text = await postgres.TextAsync("select coalesce(max(text), '') from notes where id = $1", note);
                await Task.Delay(100, Ct);
            }
            Assert.Equal("replayed", text);
            await app.StopAsync(Ct);
        }
        finally
        {
            root.Delete(recursive: true);
            keys.Delete(recursive: true);
        }
    }
}
