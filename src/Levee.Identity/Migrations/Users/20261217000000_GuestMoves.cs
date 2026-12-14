using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// A guest's work moved once, at the end of the sign-in that carries it: the sign-in's proof recorded as a move, made by its
    /// last step, its outcome the app's own claim. A guest's revision, which every move begun and every end of one of its
    /// sessions advances, so a replacement begun before either writes nothing. The sid of the token a native app's proof was
    /// asked by. A web's session's provider sid, ended with the write that signs it out. A consent's answer, kept with its
    /// ask. Refused while 0.14 decided a guest's merge and didn't finish it: 0.15 finishes none, and only 0.14's finisher
    /// knows what its send did.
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
            alter table identity.levee_guests add column revision bigint not null default 0, add column handoff_session text;
            create table identity.levee_guest_moves (
              id text primary key check (length(id) between 16 and 64),
              guest text not null check (guest <> ''),
              guest_session text not null check (guest_session <> ''),
              member text not null check (member <> ''),
              member_stamp text,
              member_session text not null check (member_session <> ''),
              proved_at timestamptz not null,
              method text not null check (method <> ''),
              evidence text,
              destination text not null check (destination <> ''),
              secret_hash bytea,
              promoter text,
              caller text,
              staff_grant text,
              state text not null check (state in ('pending', 'moving', 'done', 'abandoned', 'cancelled')),
              created_at timestamptz not null,
              expires_at timestamptz not null,
              resolved_at timestamptz
            );
            create unique index levee_guest_moves_moving on identity.levee_guest_moves (guest) where state = 'moving';
            create index levee_guest_moves_session on identity.levee_guest_moves (guest_session);
            create index levee_guest_moves_state on identity.levee_guest_moves (state, created_at);
            revoke all on table identity.levee_guest_moves from public;
            alter table identity.levee_web_sessions add column subject text, add column sid text;
            alter table identity.levee_consent_requests add column answer text check (answer in ('allow', 'deny')), add column move text;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table identity.levee_consent_requests drop column move, drop column answer;
            alter table identity.levee_web_sessions drop column sid, drop column subject;
            drop table identity.levee_guest_moves;
            alter table identity.levee_guests drop column handoff_session, drop column revision;
            create unique index levee_guests_pending_proof on identity.levee_guests (proof)
              where proof is not null and promoted_at is null and deleted_at is null;
            """);
    }
}
