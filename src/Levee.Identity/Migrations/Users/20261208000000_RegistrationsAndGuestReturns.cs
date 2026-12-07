using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// A password's registration waiting on its address's code, so one never finished is removed; and a guest's way back from
    /// another browser (its link's key, kept as a keyed HMAC, and the web it returns to), with when it was last used, and the
    /// credential a promotion keeps beside its proof, so every other a guest held ends with it.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261208000000_RegistrationsAndGuestReturns")]
    internal sealed class RegistrationsAndGuestReturns : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            -- Accounts made before this, unconfirmed, are kept: whether one was a registration left unfinished can't be told.
            create table identity.levee_registrations (
              subject text primary key references identity."AspNetUsers" ("Id") on delete cascade,
              started_at timestamptz not null
            );
            create index levee_registrations_started on identity.levee_registrations (started_at);
            revoke all on table identity.levee_registrations from public;
            alter table identity.levee_guests
              add column used_at timestamptz,
              add column keeps text,
              add column return_key bytea,
              add column return_hash bytea,
              add column return_client text,
              add column return_url text;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table identity.levee_guests
              drop column return_url, drop column return_client, drop column return_hash, drop column return_key, drop column keeps, drop column used_at;
            drop table identity.levee_registrations;
            """);
    }
}
