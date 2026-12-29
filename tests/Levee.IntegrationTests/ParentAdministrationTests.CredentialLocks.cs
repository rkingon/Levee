using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A platform write composing several credential changes (a revoke, a change of a client's access, a receipt, a key) against an
/// organization's ending, or the module's install the owner reruns at a deploy, begun between two of them: each takes the receipts,
/// then the leads, then its rows, so the ending or the install waits for the whole write, and neither is broken off as a lock cycle.
/// </summary>
public sealed partial class ParentAdministrationTests
{
    private const string AcmeClientId = $"{ClientLead}acmeacmeacmeacme";

    private static string ChangeAcme(string add, string remove) =>
        $"select levee_registered_client_admin_change(null, '{Acme}', (select id from levee_registered_client_admin_list(null, '{Acme}') where client_id = '{AcmeClientId}'), "
        + $"array[{add}]::text[], array[{remove}]::text[])";

    private static string ReceiptAt(string? scopeKey, string? parent) =>
        $"select o_id from levee_credential_receipt_issue(gen_random_uuid(), gen_random_uuid(), 'client', {Literal(scopeKey)}, null, {Literal(parent)}, "
        + "array['org.read'], null, null, null, null, null, interval '15 minutes')";

    private static string Literal(string? value) => value is null ? "null" : $"'{value}'";

    /// <summary>
    /// The ending begun between the platform's revoke of one of the organization's clients and its change of another's access:
    /// it waits for the write, then revokes what it left live.
    /// </summary>
    [Fact]
    public async Task An_ending_begun_between_a_revoke_and_a_change_of_access_waits_for_the_write()
    {
        var db = await HeldAsync();
        await OwnerAsync(db.Owner, $"""
            insert into levee_registered_client (id, client_id, hash, parent, access, issued_by)
              values (gen_random_uuid(), '{ClientLead}secondsecondseco', decode(repeat('00', 32), 'hex'), '{Acme}', array['org.read'], 'sam');
            """);
        await using var writing = await BeginAsync(db, AsPlatform);
        Assert.Equal(true, await writing.RunAsync(
            $"select levee_registered_client_admin_revoke(null, '{Acme}', (select id from levee_registered_client_admin_list(null, '{Acme}') where client_id = '{ClientLead}secondsecondseco'))"));
        await using var ending = await BeginAsync(db, AsPlatform);
        var ended = Task.Run(() => ending.RunAsync(Ending), Ct);
        await WaitingAsync(db, ending.Pid, "The ending");
        Assert.Equal("changed", await writing.RunAsync(ChangeAcme("'org.write'", "")));
        await writing.CommitAsync();

        Assert.Equal("ended", await ended);
        await ending.CommitAsync();
        Assert.Equal("0/2", await OwnerScalarAsync(db,
            $"select count(*) filter (where revoked_at is null) || '/' || count(*) from levee_registered_client where parent = '{Acme}'"));
        Assert.Equal("org.read org.write", await OwnerScalarAsync(db, $"select array_to_string(access, ' ') from levee_registered_client where client_id = '{AcmeClientId}'"));
    }

    /// <summary>
    /// The ending begun between the platform's change of the organization's client and its receipt: it waits for the write, then
    /// finds the receipt, if it's for a client at the organization, still open and refuses, taking back what it revoked; one for
    /// elsewhere leaves it to end.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_ending_begun_between_a_change_of_access_and_a_receipt_waits_for_the_write(bool atTheOrganization)
    {
        var db = await HeldAsync();
        await using var writing = await BeginAsync(db, AsPlatform);
        Assert.Equal("changed", await writing.RunAsync(ChangeAcme("'org.write'", "'org.read'")));
        await using var ending = await BeginAsync(db, AsPlatform);
        var ended = Task.Run(() => ending.RunAsync(Ending), Ct);
        await WaitingAsync(db, ending.Pid, "The ending");
        await writing.RunAsync(atTheOrganization ? ReceiptAt(null, Acme) : ReceiptAt($"{Rocket}:live", null));
        await writing.CommitAsync();

        var answered = await ended;
        await ending.CommitAsync();
        Assert.Equal(atTheOrganization ? "receipts:1" : "ended", answered);
        Assert.Equal(atTheOrganization ? 1L : 0L, await OwnerScalarAsync(db,
            $"select count(*) from levee_registered_client where parent = '{Acme}' and revoked_at is null"));
        Assert.Equal("org.write|1", await OwnerScalarAsync(db,
            $"select array_to_string(access, ' ') || '|' || access_generation from levee_registered_client where client_id = '{AcmeClientId}'"));
    }

    /// <summary>
    /// The module's install, rerun by the owner, begun after a platform write issued a key, revoked one or asked for a receipt: it
    /// waits for the write, which goes on to change a client's access and commits.
    /// </summary>
    [Theory]
    [InlineData("key")]
    [InlineData("revoke")]
    [InlineData("receipt")]
    public async Task The_modules_install_begun_inside_a_credential_write_waits_for_it(string first)
    {
        var db = await HeldAsync();
        var key = Guid.CreateVersion7();
        await OwnerAsync(db.Owner, $"""
            insert into levee_credential_lead (kind, lead, issued) values ('api_key', 'acmk_', true);
            insert into levee_api_key (id, lead, prefix, hash, scope_key, access, issued_by)
              values ('{key}', 'acmk_', 'aaaaaaaaaaaaaaaa', decode(repeat('00', 32), 'hex'), '{Rocket}:live', array['org.read'], 'sam');
            """);
        await using var writing = await BeginAsync(db, AsPlatform);
        await writing.RunAsync(first switch
        {
            "key" => $"select levee_api_key_admin_issue('{Rocket}:live', null, gen_random_uuid(), 'acmk_', 'bbbbbbbbbbbbbbbb', decode(repeat('00', 32), 'hex'), array['org.read'], null)",
            "revoke" => $"select levee_api_key_admin_revoke('{Rocket}:live', null, '{key}')",
            _ => ReceiptAt($"{Rocket}:live", null),
        });
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        int pid;
        await using (var command = new NpgsqlCommand("select pg_backend_pid()", owner))
        {
            pid = (int)(await command.ExecuteScalarAsync(Ct))!;
        }
        var installed = Task.Run(async () =>
        {
            await using var install = new NpgsqlCommand($"begin;\n{PostgresFixture.Modules}\ncommit;", owner);
            await install.ExecuteNonQueryAsync(Ct);
        }, Ct);
        await WaitingAsync(db, pid, "The install");
        Assert.Equal("changed", await writing.RunAsync(ChangeAcme("'org.write'", "")));
        await writing.CommitAsync();

        await installed;
        Assert.Equal("org.read org.write", await OwnerScalarAsync(db, $"select array_to_string(access, ' ') from levee_registered_client where client_id = '{AcmeClientId}'"));
    }
}
