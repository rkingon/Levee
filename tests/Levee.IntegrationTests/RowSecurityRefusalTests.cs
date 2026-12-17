using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// A 42501 answered as <c>scope.violation</c> only where row-level security refused a written row, told by the routine that
/// raised it, whatever language the server speaks; an EXECUTE never granted, or a refusal of Levee's own functions, is no
/// caller's scope, and stays the deployment's error it is.
/// </summary>
public sealed class RowSecurityRefusalTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Built()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        return builder.Build();
    }

    /// <summary>What <paramref name="sql"/> is refused with, as the runtime role in <paramref name="scope"/>.</summary>
    private async Task<PostgresException> RefusedAsync(string scope, string sql)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand($"select set_config('levee.scope', '{scope}', true)", connection, tx))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, tx);
        return await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task A_row_written_outside_its_scope_is_a_scope_violation_and_a_missing_grant_or_levees_own_refusal_is_not()
    {
        using var host = Built();
        var factory = host.Services.GetRequiredService<IUnitOfWorkFactory>();

        var outside = await RefusedAsync("acme", "insert into notes values (gen_random_uuid(), 'globex', 'theirs', now())");
        var ungranted = await RefusedAsync("acme", "select levee_ledger_key('acme', 'ada', 'notes.create', 'k', '')");
        var levees = await RefusedAsync("acme", "select levee_billed_send_begin(gen_random_uuid(), 'globex', 'ada', 'notes.create', 'lingo', 'translate')");

        Assert.Equal((PostgresErrorCodes.InsufficientPrivilege, PostgresErrorCodes.InsufficientPrivilege, PostgresErrorCodes.InsufficientPrivilege),
            (outside.SqlState, ungranted.SqlState, levees.SqlState));
        Assert.Equal(LeveeErrors.ScopeViolation, factory.Classify(outside)?.Code);
        Assert.Null(factory.Classify(ungranted));
        Assert.Null(factory.Classify(levees));
    }

    /// <summary>
    /// A server whose messages are in another language (lc_messages), which the suite's images can't run: its refusal told by
    /// its routine alone, and one whose server named none left unclassified, as is a refused EXECUTE in its words.
    /// </summary>
    [Fact]
    public void A_refusal_in_another_language_is_told_by_its_routine_alone()
    {
        using var host = Built();
        var factory = host.Services.GetRequiredService<IUnitOfWorkFactory>();
        static PostgresException Refused(string text, string? routine) =>
            new(text, "FEHLER", "ERROR", PostgresErrorCodes.InsufficientPrivilege, routine: routine);

        Assert.Equal(LeveeErrors.ScopeViolation,
            factory.Classify(Refused("neue Zeile verletzt Policy für Sicherheit auf Zeilenebene für Tabelle »notes«", "ExecWithCheckOptions"))?.Code);
        Assert.Null(factory.Classify(Refused("neue Zeile verletzt Policy für Sicherheit auf Zeilenebene für Tabelle »notes«", null)));
        Assert.Null(factory.Classify(Refused("new row violates row-level security policy for table \"notes\"", null)));
        Assert.Null(factory.Classify(Refused("keine Berechtigung für Funktion levee_ledger_key", "aclcheck_error")));
    }
}
