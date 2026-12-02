namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>
    /// The app's login roles (the runtime role, the jobs role, a drain's), made where they aren't, as logins with no
    /// password, and held where they are to what Levee's grants and the Host's start accept: no superuser, no bypassing
    /// row-level security, no making roles or databases, no replication. PUBLIC's defaults that reach the app's schema are
    /// revoked (<c>create</c> and <c>usage</c> on <c>public</c>, <c>temporary</c> on the database), so a login Levee's grants
    /// don't name can't use <c>public</c> through PUBLIC. Run before the grants, each deploy, safe to run again, by a role
    /// that makes roles: the owner, or a managed database's master. Each of PUBLIC's grants is revoked as the role that made it
    /// (the owner's as the owner), so where PUBLIC still holds one the role running this is that role, inherits it, or can
    /// <c>set role</c> to it (RDS's master granted the owner <c>with inherit false, set true</c>), and is refused naming the
    /// grant otherwise; where PUBLIC holds nothing there's nothing to revoke. Each role's password, or the hosting's own way in (an IAM token), is the Tool's to set
    /// from its secrets: Levee never holds one.
    /// </summary>
    public static string Roles(params string[] roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        if (roles.Length == 0)
        {
            throw new ArgumentException("Name the roles to make: the app's runtime role, and the jobs role with jobs.", nameof(roles));
        }
        foreach (var role in roles)
        {
            Identifier(role, nameof(roles));
        }
        // Each attribute changed only where it's wrong: naming one at all (nosuperuser, nobypassrls, noreplication) takes a
        // superuser on Postgres 15 and before, which a managed database's owner isn't, so a role already right is left alone.
        return string.Concat(roles.Distinct(StringComparer.Ordinal).Select(role => $"""
            do $levee$
            declare r record;
            begin
              if '{role}' in (current_user, ({PublicOwner}), ({DatabaseOwner})) then
                raise exception '{role} is the owner, or the role running Levee''s roles: the app''s roles own nothing.'
                  using hint = 'Fix: name the app''s runtime role and the jobs role, logins of their own, never the owner.';
              end if;
              select * into r from pg_catalog.pg_roles where rolname = '{role}';
              if not found then
                create role {role} login;
                return;
              end if;
              if not r.rolcanlogin then alter role {role} login; end if;
              if r.rolsuper then alter role {role} nosuperuser; end if;
              if r.rolbypassrls then alter role {role} nobypassrls; end if;
              if r.rolcreaterole then alter role {role} nocreaterole; end if;
              if r.rolcreatedb then alter role {role} nocreatedb; end if;
              if r.rolreplication then alter role {role} noreplication; end if;
            end $levee$;

            """))
            + RevokedFromPublic(
                "create and usage on schema public",
                "pg_catalog.pg_namespace o, pg_catalog.aclexplode(coalesce(o.nspacl, pg_catalog.acldefault('n', o.nspowner))) a where o.nspname = 'public' and a.grantee = 0 and a.privilege_type in ('CREATE', 'USAGE')",
                "revoke create, usage on schema public from public")
            + RevokedFromPublic(
                "temporary on the database",
                "pg_catalog.pg_database o, pg_catalog.aclexplode(coalesce(o.datacl, pg_catalog.acldefault('d', o.datdba))) a where o.datname = pg_catalog.current_database() and a.grantee = 0 and a.privilege_type = 'TEMPORARY'",
                "execute format('revoke temporary on database %I from public', pg_catalog.current_database())");
    }

    private const string PublicOwner = "select pg_catalog.pg_get_userbyid(nspowner) from pg_catalog.pg_namespace where nspname = 'public'";

    private const string DatabaseOwner = "select pg_catalog.pg_get_userbyid(datdba) from pg_catalog.pg_database where datname = pg_catalog.current_database()";

    /// <summary>
    /// A revoke from PUBLIC, as each role that granted what PUBLIC holds: Postgres takes back only the revoking role's own grants
    /// (a superuser's, the owner's), so anyone else's revoke is a warning that changes nothing, or refused outright when it holds
    /// nothing on the object. Each grantor's is revoked as that grantor, by <c>set role</c> for that revoke alone where it isn't
    /// the role running this, and what PUBLIC still holds after is refused, naming who granted it. <paramref name="held"/> is
    /// what PUBLIC holds, row by row with its grantor (<c>a.grantor</c>); where it holds nothing, nothing's revoked.
    /// </summary>
    private static string RevokedFromPublic(string what, string held, string revoke) => $"""
        do $levee$
        declare
          was text := pg_catalog.current_setting('role');
          me text := current_user;
          granted_by text;
          remaining text;
        begin
          for granted_by in select distinct pg_catalog.pg_get_userbyid(a.grantor) from {held} loop
            if granted_by = me then
              {revoke};
            else
              begin
                perform pg_catalog.set_config('role', granted_by, true);
                {revoke};
                perform pg_catalog.set_config('role', was, true);
              exception when insufficient_privilege then
                -- No set role to it: a role inheriting it revokes as it all the same.
                begin
                  {revoke};
                exception when insufficient_privilege then
                  null;
                end;
              end;
            end if;
          end loop;
          select pg_catalog.string_agg(distinct pg_catalog.quote_ident(pg_catalog.pg_get_userbyid(a.grantor)), ', ') into remaining from {held};
          if remaining is not null then
            raise exception 'PUBLIC still holds {what}, granted by %, and Postgres takes a grant back only as the role that made it, which % neither is nor can set role to.', remaining, me
              using hint = pg_catalog.format('Fix: grant %s to %I with inherit false, set true (the role that made each may), or revoke it as %s.', remaining, me, remaining);
          end if;
        end $levee$;

        """;
}
