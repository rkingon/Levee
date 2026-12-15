using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// A guest's work moved once, by its web's merge at the end of the web's sign-in, its outcome the app's own claim; a guest's
    /// revision, which a move begun advances, so the sweep that read the guest idle before removes nothing. A native app's
    /// handoff proofs and a guest's links go, with every one outstanding: no sign-in carries a guest any other way. Refused
    /// while 0.14 decided a guest's merge and didn't finish it: 0.15 finishes none, and only 0.14's finisher knows what its
    /// send did.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261217000000_GuestMoves")]
    internal sealed class GuestMoves : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            do $$
            declare v_unfinished text;
            begin
              select string_agg(subject, ', ' order by decided_at) into v_unfinished from identity.levee_guests
                where member is not null and promoted_at is null and deleted_at is null;
              if v_unfinished is not null then
                raise exception 'A guest''s merge 0.14 decided isn''t finished (%), and 0.15 finishes none', v_unfinished
                  using hint = 'Fix: run 0.14 until its sweep has finished them (select subject, member, decided_at from identity.levee_guests where member is not null and promoted_at is null and deleted_at is null returns none), then deploy again. One 0.14 logged at Error as too old to send is an operator''s to settle under 0.14 first.';
              end if;
            end $$;
            drop index if exists identity.levee_guests_pending_proof;
            alter table identity.levee_guests add column revision bigint not null default 0,
              drop column handoff_hash, drop column handoff_client, drop column handoff_authorization, drop column handoff_until,
              drop column keeps, drop column return_key, drop column return_hash, drop column return_client, drop column return_url;
            create table identity.levee_guest_moves (
              id text primary key check (length(id) between 16 and 64),
              guest text not null check (guest <> ''),
              guest_session text not null check (guest_session <> ''),
              member text not null check (member <> ''),
              client text not null check (client <> ''),
              promoter text,
              state text not null check (state in ('pending', 'moving', 'done', 'abandoned', 'cancelled', 'gone')),
              created_at timestamptz not null,
              expires_at timestamptz not null,
              resolved_at timestamptz
            );
            create unique index levee_guest_moves_moving on identity.levee_guest_moves (guest) where state = 'moving';
            create index levee_guest_moves_state on identity.levee_guest_moves (state, created_at);
            revoke all on table identity.levee_guest_moves from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop table identity.levee_guest_moves;
            alter table identity.levee_guests drop column revision,
              add column handoff_hash bytea, add column handoff_client text, add column handoff_authorization text, add column handoff_until timestamptz,
              add column keeps text, add column return_key bytea, add column return_hash bytea, add column return_client text,
              add column return_url text;
            create unique index levee_guests_pending_proof on identity.levee_guests (proof)
              where proof is not null and promoted_at is null and deleted_at is null;
            """);
    }
}
