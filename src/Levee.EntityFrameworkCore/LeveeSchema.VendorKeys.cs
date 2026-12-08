namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    internal const string VendorKeySecretTable = "levee_vendor_key_secret";

    /// <summary>The runtime role's one way to the secret: what the grants give it, and the start check asks for.</summary>
    internal static string VendorKeySecretFunction(string schema) => $"{schema}.levee_vendor_key_secret()";

    /// <summary>
    /// The secret a vendor's idempotency key is made under (0.11.0): made once with the schema and kept, so every Host, of any
    /// release, makes one send's key the same, and never changed, since a key made under another is a new act at the vendor.
    /// The runtime role reads it through <c>levee_vendor_key_secret()</c> alone and reaches the table not at all: it guards
    /// the key against those the vendor shows it to, and the role already sends as the platform to that vendor.
    /// </summary>
    private static string VendorKeys(string schema) => $"""
            create table if not exists {schema}.{VendorKeySecretTable} (
              one boolean primary key default true check (one),
              secret bytea not null check (octet_length(secret) = 32)
            );
            revoke all on {schema}.{VendorKeySecretTable} from public;
            insert into {schema}.{VendorKeySecretTable} (secret)
              select decode(replace(gen_random_uuid()::text || gen_random_uuid()::text, '-', ''), 'hex')
              on conflict (one) do nothing;
            create or replace function {VendorKeySecretFunction(schema)} returns bytea
              language sql stable security definer set search_path = {schema}, pg_temp
              as $$ select secret from {schema}.{VendorKeySecretTable} $$;
            revoke all on function {VendorKeySecretFunction(schema)} from public;
            do $levee$
            begin
              if to_regprocedure('{schema}.levee_runtime()') is not null then
                execute format('grant execute on function {VendorKeySecretFunction(schema)} to %I', {schema}.levee_runtime());
              end if;
            end $levee$;
            """;
}
