using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// Each account's login of a scheme the app provisions, from its attachment until the app's write for it commits: the
    /// partition it's provisioned in, what the provider answered and the address it said, each as they were first, so every
    /// send of it is the same and judged by the same address. Kept past the login's removal, so the same login attached
    /// again is provisioned where it first was, or not again.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261214000012_Provisionings")]
    internal sealed class Provisionings : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            create table identity.levee_provisionings (
              subject text not null references identity."AspNetUsers" ("Id") on delete cascade,
              provider character varying(128) not null check (provider <> ''),
              provider_key character varying(128) not null check (provider_key <> ''),
              partition text not null check (partition <> ''),
              evidence text,
              address text,
              attached_at timestamptz not null,
              done_at timestamptz,
              primary key (subject, provider, provider_key)
            );
            create index levee_provisionings_waiting on identity.levee_provisionings (attached_at, subject, provider, provider_key) where done_at is null;
            revoke all on table identity.levee_provisionings from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("drop table identity.levee_provisionings;");
    }
}
