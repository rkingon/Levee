using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Pgvector;
using Pgvector.Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A context with a column a provider plugin maps (pgvector's <c>vector</c>), configured as the app configures it and nowhere
/// else: migrated, its aggregates held from its own model, and one saved, as the app's role.
/// </summary>
public sealed class ProviderPluginTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The app's own image, which carries the extension.
    private const string Image = "pgvector/pgvector:pg17";

    [DbContext(typeof(PassagesDb))]
    [Migration("20261207000000_Passages")]
    private sealed class PassagesMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase().Annotation("Npgsql:PostgresExtension:vector", ",,");
            migrationBuilder.CreateTable("passages", table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant = table.Column<string>(type: "text", nullable: false),
                text = table.Column<string>(type: "text", nullable: false),
                embedding = table.Column<Vector>(type: "vector(3)", nullable: false),
            }, constraints: table => table.PrimaryKey("PK_passages", x => x.id));
            migrationBuilder.EnableScopeIsolation("passages", "tenant");
            migrationBuilder.HoldAggregates<PassagesDb>();
        }
    }

    [Fact]
    public async Task A_context_with_a_vector_column_migrates_holds_its_aggregates_and_saves_one()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Image,
            Migrate = async (owner, ct) =>
            {
                await using var db = new PassagesDb(new DbContextOptionsBuilder<PassagesDb>().UseNpgsql(owner, o => o.UseVector())
                    // The migration is written by hand, with no model snapshot to compare against.
                    .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)).Options);
                await db.Database.MigrateAsync(ct);
            },
        }, Ct);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Configuration.AddInMemoryCollection(postgres.Settings);
        builder.Services.AddSingleton(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "app", o => o.Builder = b => b.UseVector()));
        builder.Services.AddDbContext<PassagesDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>(), n => n.UseVector()));
        builder.Services.AddScoped<IPassages, EfPassages>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<PassagesDb>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        // Not started: the catalog's other operations name roots this context doesn't map. The first unit of work refuses an
        // aggregate whose triggers the model says are missing, as the start does.
        using var host = builder.Build();
        var id = Guid.CreateVersion7();

        var kept = await host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new KeepPassage(id, "acme", "levees hold", [1, 0, 0.5f]), new Member("ada@acme", "acme"), Ct);

        Assert.True(kept.IsSuccess, kept.Error?.Message);
        Assert.Equal("[1,0,0.5]", await AsAppAsync(postgres.App, "acme", $"select embedding::text from passages where id = '{id}'"));
        Assert.Equal("", await AsAppAsync(postgres.App, "globex", $"select embedding::text from passages where id = '{id}'"));
        Assert.Equal("levee_aggregate_root", await AsAppAsync(postgres.App, "acme",
            "select string_agg(tgname, ',') from pg_trigger where tgrelid = 'passages'::regclass and not tgisinternal"));
    }

    [Fact]
    public void A_context_with_a_plugins_column_and_no_design_time_factory_is_refused_naming_the_factory()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL").HoldAggregates<UnfactoredPassagesDb>());

        Assert.StartsWith(PostgresChecks.HoldModelUnbuilt.Format(nameof(UnfactoredPassagesDb), refused.InnerException!.Message), refused.Message, StringComparison.Ordinal);
        Assert.Contains("'Vector'", refused.InnerException.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_context_whose_constructor_takes_more_than_its_options_is_made_by_its_factory()
    {
        var held = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL").HoldAggregates<ClockedPassagesDb>();

        Assert.Contains("passages", Assert.Single(held.Operations.OfType<SqlOperation>()).Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void A_model_invalid_in_itself_is_refused_with_EFs_reason()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL").HoldAggregates<KeylessDb>());

        Assert.Equal(PostgresChecks.HoldModelUnbuilt.Format(nameof(KeylessDb), refused.InnerException!.Message), refused.Message);
        Assert.Contains("primary key", refused.InnerException.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_context_with_two_design_time_factories_is_refused_naming_both()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL").HoldAggregates<TwiceFactoredPassagesDb>());

        Assert.Contains(nameof(DesignTimeTwiceFactoredPassagesDb), refused.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(OtherDesignTimeTwiceFactoredPassagesDb), refused.Message, StringComparison.Ordinal);
        Assert.StartsWith($"{nameof(TwiceFactoredPassagesDb)} has more than one design-time factory", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_factory_for_a_context_derived_from_it_isnt_the_contexts_own()
    {
        var held = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL").HoldAggregates<CataloguesDb>();

        var sql = Assert.Single(held.Operations.OfType<SqlOperation>()).Sql;
        Assert.Contains("held_catalogues", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("passages", sql, StringComparison.Ordinal);
    }

    /// <summary>As the app's role, in <paramref name="tenant"/>'s scope.</summary>
    private static async Task<string> AsAppAsync(string app, string tenant, string sql)
    {
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, transaction) { Parameters = { new() { Value = tenant } } })
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
    }
}
