using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// Third-party clients the provider learned of (by a metadata document, or registering), each counted towards its hour's
    /// limit and kept while it's used; and a consent asked for, one use, holding the authorization request it answers.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261210000000_ThirdPartyClients")]
    internal sealed class ThirdPartyClients : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            create table identity.levee_third_party_clients (
              client_id text primary key,
              kind text not null check (kind in ('metadata', 'registered')),
              address text,
              created_at timestamptz not null,
              used_at timestamptz,
              fresh_until timestamptz
            );
            create index levee_third_party_clients_created on identity.levee_third_party_clients (kind, created_at);
            revoke all on table identity.levee_third_party_clients from public;
            create table identity.levee_consent_requests (
              id uuid primary key,
              subject text not null,
              client_id text not null,
              request jsonb not null,
              partitions text[] not null,
              created_at timestamptz not null,
              consumed_at timestamptz
            );
            create index levee_consent_requests_created on identity.levee_consent_requests (created_at);
            revoke all on table identity.levee_consent_requests from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop table identity.levee_consent_requests;
            drop table identity.levee_third_party_clients;
            """);
    }
}
