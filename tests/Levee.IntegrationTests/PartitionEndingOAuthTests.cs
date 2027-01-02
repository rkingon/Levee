using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A partition's ending against a consent its person finishes through the app's own callback, in a write of the partition the
/// ending waits for, through the dispatcher as the runtime role: the consent kept, and then retired by the ending.
/// </summary>
public sealed class PartitionEndingOAuthTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private const string Acme = "acme";

    private sealed record Database(string Owner, string App);

    private readonly DirectoryInfo _ring = Directory.CreateTempSubdirectory("levee-ring-");
    private readonly SharedWire _api = new((_, _) => Task.FromResult(SharedWire.Json(HttpStatusCode.OK, """{"count":3}""")));
    private readonly SharedWire _tokens = new((_, _) => Task.FromResult(SharedWire.Token("a-1", "r-1")));

    public void Dispose()
    {
        _api.Dispose();
        _tokens.Dispose();
        _ring.Delete(recursive: true);
    }

    /// <summary>What each module keeping a partition's rows ends them with, standing in for its own until its release ships it.</summary>
    private static string ModuleEnds => string.Concat(LeveeSchema.EndingModules.Select(m => $"""
        create or replace function levee_partition_end_{m.Module}(p_partition text) returns void language plpgsql security definer set search_path = public, pg_temp
          as $$ begin perform 1; end $$;
        revoke all on function levee_partition_end_{m.Module}(text) from public;

        """));

    private async Task<Database> DatabaseAsync()
    {
        var name = $"ending_oauth_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {VendorLinksDb.Sql}
            {LeveeSchema.RemoveAtEnding(VendorLinksDb.Table)}
            {PostgresFixture.Held<VendorLinksDb>()}
            {ModuleEnds}
            {LeveeSchema.Grants("app")}
            """);
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, Acme, "ada", ["owner"], Ct);
        await transaction.CommitAsync(Ct);
        return new(owner, app);
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static async Task<object?> ScalarAsync(Database db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>Until an ending of the database polls for its partition's fence; the query itself is hidden across roles, so only the wait tells.</summary>
    private static async Task PollingAsync(Database db)
    {
        var deadline = DateTime.UtcNow + Patience;
        while ((long)(await ScalarAsync(db, "select count(*) from pg_stat_activity where datname = current_database() and wait_event = 'PgSleep'"))! == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The ending never polled for the partition's fence.");
            await Task.Delay(25, Ct);
        }
    }

    private IHost Build(Database db)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddDbContext<VendorLinksDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<IVendorLinks, EfVendorLinks>();
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m.Role("owner", "ending_oauth.close", "ending_oauth.write")));
        builder.Services.AddLeveePostgres<VendorLinksDb>();
        // The probes' context maps none of the roots the shared catalog's versioned operations edit, and none is sent here.
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddSingleton<IAccessPolicy, EndingAccess>();
        builder.Services.AddDataProtection().SetApplicationName("levee-ending-oauth-tests").PersistKeysToFileSystem(_ring);
        builder.Services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("consent_drive_authorization_code"), _tokens);
        builder.Services.AddSingleton(new ConsentDriveSettings(new Uri("https://auth.drive.test/oauth/authorize"), new Uri("https://auth.drive.test/oauth/token")));
        builder.Services.AddLeveeProvider<ConsentDriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _api)
            .AddLeveeAuthorizationCode<ConsentDriveSettings>(s => new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, "app", "s3cret", new Uri("https://app.test/drive/callback")),
                o => o.Scope = "files.read");
        return builder.Build();
    }

    /// <summary>
    /// A person's consent, begun, comes back to the app's callback, whose write of the account holds its unit open while the
    /// account's close waits: the finish keeps the consent's tokens beside it, neither refused nor held up by the ending that never
    /// queues, the write commits, and the close ends the account after it, retiring the grant.
    /// </summary>
    [Fact]
    public async Task A_consent_finished_in_a_write_the_ending_waits_for_is_kept_and_the_ending_retires_it()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = new Person("ada");
        var link = Guid.CreateVersion7();
        var gate = Guid.CreateVersion7().ToString("N");
        var begun = await dispatcher.SendAsync(new ConnectEndingVendor(link, Acme), ada, Ct);
        Assert.True(begun.IsSuccess, begun.Error?.Message);

        var finishing = Task.Run(() => dispatcher.SendAsync(new FinishEndingVendor(link, new OAuthConsentCallback(Acme, begun.Value.State, "code-1"), gate), ada, Ct), Ct);
        await EndingGate.For(gate).Reached.Task.WaitAsync(Patience, Ct);
        var closing = Task.Run(() => dispatcher.SendAsync(new CloseVendorAccount(Acme), ada, Ct), Ct);
        await PollingAsync(db);
        EndingGate.For(gate).Released.TrySetResult();
        var finished = await finishing.WaitAsync(Patience, Ct);
        var closed = await closing.WaitAsync(Patience, Ct);

        Assert.True(finished.IsSuccess, finished.Error?.Message);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Single(_tokens.Sent, s => s.Body.StartsWith("grant_type=authorization_code", StringComparison.Ordinal));
        Assert.Equal(1L, await ScalarAsync(db, $"select count(*) from levee_audit where scope = '{Acme}' and operation = 'ending_oauth.finish'"));
        // Only a consent's tokens kept issue one; a retirement leaves the issuance as it was.
        Assert.Equal("1:none:true", await ScalarAsync(db, $"""
            select string_agg(issuance || ':' || state || ':' || (access_token is null and refresh_token is null), ',') from levee_oauth_grant where scope = '{Acme}'
            """));
        Assert.Equal(0L, await ScalarAsync(db, $"select count(*) from {VendorLinksDb.Table}"));
    }
}
