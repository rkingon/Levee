using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>A password's registration whose address's code never came is removed; an account with no address by design is kept.</summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task A_registration_whose_code_never_came_is_removed_and_one_finished_or_unconfirmed_by_design_is_kept()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords()));
        var (abandoned, finished) = (Address(), Address());
        using (var http = Client(app))
        {
            using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", abandoned), ("Password", "Correct-horse-7"), ("ReturnUrl", "/"));
        }
        using (var http = Client(app))
        {
            using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", finished), ("Password", "Correct-horse-7"), ("ReturnUrl", "/"));
            using var verified = await VerifyAsync(http, finished);
        }
        // A password with no code declared: no address to confirm, so nothing waits on one.
        await using var plain = await HostAsync(db);
        using (var http = Client(plain))
        {
            using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", "plain-" + Guid.NewGuid().ToString("N")), ("Password", "Correct-horse-7"), ("ReturnUrl", "/"));
        }
        var before = await CountAsync(db, """select count(*) from identity."AspNetUsers" where not "EmailConfirmed" and not "PhoneNumberConfirmed" """);
        await OwnerAsync(db, "update identity.levee_registrations set started_at = now() - interval '2 hours'");

        await SweepAsync(app);

        Assert.Equal(before - 1, await CountAsync(db, """select count(*) from identity."AspNetUsers" where not "EmailConfirmed" and not "PhoneNumberConfirmed" """));
        Assert.Equal(1L, await CountAsync(db, $"""select count(*) from identity."AspNetUsers" where "NormalizedEmail" = upper('{finished}') and "EmailConfirmed" """));
        Assert.Equal(0L, await CountAsync(db, "select count(*) from identity.levee_registrations"));
    }

    [Fact]
    public async Task A_registrations_code_after_its_account_was_removed_signs_no_one_in()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Codes(m.Passwords()));
        using var http = Client(app);
        var address = Address();
        using var registered = await PostAsync(http, "Identity/Account/Register", "Password", ("Name", address), ("Password", "Correct-horse-7"), ("ReturnUrl", "/"));
        await OwnerAsync(db, "update identity.levee_registrations set started_at = now() - interval '2 hours'");
        await SweepAsync(app);

        using var verified = await VerifyAsync(http, address);

        Assert.True(verified.StatusCode != System.Net.HttpStatusCode.Redirect, verified.Headers.Location?.ToString());
        Assert.Equal(0L, await CountAsync(db, $"""select count(*) from identity."AspNetUsers" where "NormalizedEmail" = upper('{address}')"""));
    }

    private static async Task<long> CountAsync(Database db, string sql)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, owner);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
