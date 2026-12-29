using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// What a staff member last granted a client on a resource under a grant, which their next connection's page starts from: the
    /// words, those of them that were writes as the page showed them, and the authorization it came from, whose explicit
    /// revocation forgets it.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261228000000_StaffChoices")]
    internal sealed class StaffChoices : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            create table identity.levee_staff_choices (
              subject text not null references identity."AspNetUsers" ("Id") on delete cascade,
              grant_id uuid not null,
              application_id text not null,
              resource text not null,
              authorization_id text not null,
              granted text[] not null,
              writes text[] not null,
              recorded_at timestamptz not null,
              primary key (subject, grant_id, application_id, resource)
            );
            create index levee_staff_choices_authorization on identity.levee_staff_choices (authorization_id);
            revoke all on table identity.levee_staff_choices from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop table identity.levee_staff_choices;
            """);
    }
}
