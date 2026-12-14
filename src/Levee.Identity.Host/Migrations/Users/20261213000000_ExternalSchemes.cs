using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// The issuer each supplied scheme's name was first attached a login by: a login is found by its scheme's name and the
    /// provider's subject, so a name another issuer answers for would sign its subjects into the first's accounts. Kept for
    /// good, past its last login: the identity role may add a name, never move or free one.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261213000000_ExternalSchemes")]
    internal sealed class ExternalSchemes : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            create table identity.levee_external_schemes (
              name character varying(128) primary key check (name <> ''),
              issuer text not null check (issuer <> ''),
              bound_at timestamptz not null
            );
            revoke all on table identity.levee_external_schemes from public;
            create function identity.levee_external_schemes_kept() returns trigger language plpgsql as $$
            begin
              raise exception 'a scheme''s name is its issuer''s for good: % is never moved or freed', old.name;
            end;
            $$;
            revoke all on function identity.levee_external_schemes_kept() from public;
            create trigger levee_external_schemes_kept before update or delete on identity.levee_external_schemes
              for each row execute function identity.levee_external_schemes_kept();
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop table identity.levee_external_schemes;
            drop function identity.levee_external_schemes_kept();
            """);
    }
}
