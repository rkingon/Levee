using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

public sealed partial class ReleaseUpgradeTests
{
    private const string ClientsUnit = "select set_config('levee.platform', 'on', true), set_config('levee.system', 'on', true), set_config('levee.subject', 'levee.clients', true)";

    /// <summary>
    /// API access' version 5 changes a client's access in place: an installation of version 4, its clients adopted and issued,
    /// upgraded keeps every one as it was (generation 0, never edited, an adoption's words kept as adopted), found by a Host from
    /// before as before; a change then, and the install and grants run again, keep the change, the adopted words apart from it, and
    /// a Host from before still refusing the changed client.
    /// </summary>
    [Fact]
    public async Task A_version_4_api_access_upgraded_keeps_its_clients_and_a_rerun_keeps_a_change_made_since()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.27.0");
        var owner = await InstalledAsync("client_access",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        // As version 4 left it: none of version 5's columns or functions.
        await OwnerAsync(owner, $"""
            alter table levee_registered_client drop column access_generation, drop column edited_at, drop column adopted_access;
            {string.Concat(LeveeSchema.ChangedClientFunctions("public").Select(f => $"drop function {f};\n"))}
            update levee_module set version = 4 where name = 'api_access';
            """);
        var (adopted, issued) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await OwnerAsync(owner, $"""
            insert into levee_registered_client (id, client_id, hash, scope_key, access, issued_by, adopted)
              values ('{adopted}', 'ledger-sync', sha256('s'::bytea), 'acme:live', array['integration'], '{ClientText.Adopter}', true),
                     ('{issued}', 'lvs_aaaaaaaaaaaaaaaa', sha256('s'::bytea), 'acme:live', array['integration'], 'ada', false);
            """);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;
        const string Rows = "select string_agg(client_id || ':' || array_to_string(access, ' ') || ':' || coalesce(array_to_string(adopted_access, ' '), '-') || ':' "
            + "|| access_generation || ':' || (edited_at is not null), ',' order by client_id) from levee_registered_client";
        var upgraded = await OwnerScalarAsync(owner, Rows);
        var foundBefore = await AppStepsAsync(app, ClientsUnit, "select count(*) from levee_registered_client_take('lvs_aaaaaaaaaaaaaaaa')");

        await AppStepsAsync(app, "select set_config('levee.platform', 'on', true), set_config('levee.subject', 'crm', true)",
            $"select levee_registered_client_admin_change('acme:live', null, '{adopted}', array['signed-in'], array[]::text[])");
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Equal("ledger-sync:integration:integration:0:false,lvs_aaaaaaaaaaaaaaaa:integration:-:0:false", upgraded);
        Assert.Equal(1L, foundBefore);
        Assert.Equal("ledger-sync:integration signed-in:integration:0:true,lvs_aaaaaaaaaaaaaaaa:integration:-:0:false", await OwnerScalarAsync(owner, Rows));
        Assert.Equal(0L, await AppStepsAsync(app, ClientsUnit, "select count(*) from levee_registered_client_take('ledger-sync')"));
        Assert.Equal(ApiAccessSchema.Version, await OwnerScalarAsync(owner, "select version from levee_module where name = 'api_access'"));
    }
}
