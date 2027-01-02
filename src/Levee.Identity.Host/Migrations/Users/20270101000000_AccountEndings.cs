using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// Each account ended, written in the app's transaction by Levee's function (<c>levee_identity_account_end</c>) and refused
    /// everywhere from that commit, and the provider's proofs that the store it reaches is the one that transaction does: a nonce
    /// it writes on its own connection for the subject it's ending, which the function spends as it finds it. An ending is kept
    /// once its finisher has erased the rest, since a token validated where it's presented outlives the account's row; its
    /// addresses, what the finisher erases the codes sent to, go as it finishes.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20270101000000_AccountEndings")]
    internal sealed class AccountEndings : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            create table identity.levee_store_proofs (
              nonce uuid primary key,
              subject text not null check (subject <> ''),
              made_at timestamptz not null
            );
            create table identity.levee_account_endings (
              subject text primary key check (subject <> ''),
              ended_at timestamptz not null,
              addresses text[],
              finished_at timestamptz,
              check (finished_at is null or addresses is null)
            );
            create index levee_account_endings_unfinished on identity.levee_account_endings (ended_at) where finished_at is null;
            revoke all on table identity.levee_store_proofs from public;
            revoke all on table identity.levee_account_endings from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop table identity.levee_account_endings;
            drop table identity.levee_store_proofs;
            """);
    }
}
