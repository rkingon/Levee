using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// A native app's guest: the attested device it was started on (a keyed HMAC, its key kept protected by the key ring), for
    /// that device's quota; and the one proof that carries it into the app's sign-in, kept as a hash, bound to its client and
    /// session, spent once.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261209000000_NativeGuests")]
    internal sealed class NativeGuests : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table identity.levee_guests
              add column device bytea,
              add column handoff_hash bytea,
              add column handoff_client text,
              add column handoff_authorization text,
              add column handoff_until timestamptz;
            create index levee_guests_device on identity.levee_guests (device, created_at) where device is not null;
            create table identity.levee_keys (
              purpose text primary key check (purpose <> ''),
              key bytea not null
            );
            revoke all on table identity.levee_keys from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop table identity.levee_keys;
            drop index identity.levee_guests_device;
            alter table identity.levee_guests
              drop column handoff_until, drop column handoff_authorization, drop column handoff_client, drop column handoff_hash, drop column device;
            """);
    }
}
