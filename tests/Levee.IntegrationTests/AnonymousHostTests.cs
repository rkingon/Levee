using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An app that signs no one in pays nothing for sign-in or membership: no Levee.Identity registered, no roles declared, no
/// identity role or schema, and its anonymous callers answered as they always were.
/// </summary>
public sealed class AnonymousHostTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_Host_with_no_sign_in_answers_anyone_as_before_and_keeps_no_membership()
    {
        var name = $"anonymous_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<Sample.Adapters.SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
        builder.Services.AddSingleton<IAccessPolicy, AnonymousAccess>();
        await using var host = builder.Build();
        host.MapLeveeOperations(_ => new AnonymousPrincipal());
        await host.StartAsync(Ct);
        using var http = new HttpClient(host.GetTestServer().CreateHandler()) { BaseAddress = new Uri("https://localhost/") };

        using var pinged = await http.PostAsync("ops/identity.ping", JsonContent.Create(new { }), Ct);
        using var scoped = await http.PostAsync("ops/identity.tenant_read", JsonContent.Create(new { scope = "acme:live" }), Ct);

        Assert.Equal(HttpStatusCode.OK, pinged.StatusCode);
        Assert.Equal("\"Anonymous\"", await pinged.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Forbidden, scoped.StatusCode);
        Assert.Null(host.Services.GetService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>());
        await using var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString);
        await owner.OpenAsync(Ct);
        await using var kept = new NpgsqlCommand("select to_regnamespace('identity') is null and not exists (select from levee_membership)", owner);
        Assert.Equal(true, await kept.ExecuteScalarAsync(Ct));
    }
}
