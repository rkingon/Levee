using System.Text.RegularExpressions;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A provisioning judged before its write: the address the login's provider said when it was attached, asked of its
/// tenant's trust as it is at each send, while the scheme still provisions the partition it was recorded in. Nothing is
/// written otherwise, whichever path sends it; a write committed before is still acknowledged. A login whose provisioning
/// waits is no way in.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>Moves the account's waiting provisioning past the sweep's settling time.</summary>
    private static async Task SettledAsync(Database db, string account)
    {
        await using var identity = AsIdentity(db);
        await identity.OpenAsync(Ct);
        await using var settle = new NpgsqlCommand("update identity.levee_provisionings set attached_at = attached_at - interval '6 minutes' where subject = @subject", identity);
        settle.Parameters.AddWithValue("subject", account);
        await settle.ExecuteNonQueryAsync(Ct);
    }

    private const string NotAdmitted = "That sign-in isn't admitted here, so you weren't signed in.";

    [Fact]
    public async Task A_first_sign_in_its_tenant_doesnt_vouch_for_writes_nothing_and_only_its_first_address_vouched_for_admits_it()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject, outside) = (Keys(), Guid.NewGuid().ToString("N"), Domain());
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);

        var refused = await SignInWithAsync(app, provider, name, subject, $"{subject}@{outside}");
        var account = (await HolderOfAsync(app, name, subject))!;
        var made = ProvisionedSchemes.Sent.ContainsKey(account);
        var waiting = await RecordAsync(db, account, name);
        // Its provider says an address the tenant vouches for now: the one judged is still the first's.
        var later = await SignInWithAsync(app, provider, name, subject);
        var members = await MembersAsync(app, partition);
        SuppliedTrust.Domains[name] = [ProvisionedSchemes.Domains[name], outside];
        var admitted = await SignInWithAsync(app, provider, name, subject);

        Assert.Null(refused.Location);
        Assert.Contains(NotAdmitted, refused.Page, StringComparison.Ordinal);
        Assert.False(made);
        Assert.Equal((false, true), waiting);
        Assert.Null(later.Location);
        Assert.Contains(NotAdmitted, later.Page, StringComparison.Ordinal);
        Assert.DoesNotContain(members, m => m.Subject == account);
        Assert.Equal("/", admitted.Location);
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal((true, false), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task A_first_sign_in_whose_provider_says_no_verified_address_writes_nothing()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, name);
        using var back = await BackAsync(http, provider.Approve(challenged, subject, At(name, subject), verified: false));
        var page = await TextAsync(back);
        var account = (await HolderOfAsync(app, name, subject))!;

        Assert.Null(back.Headers.Location);
        Assert.Contains(NotAdmitted, page, StringComparison.Ordinal);
        Assert.Equal(0, Effects(partition, account));
        Assert.Equal((false, true), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task A_trust_read_that_fails_writes_nothing_and_the_sweep_provisions_it_once_it_reads()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        SuppliedTrust.Failing[name] = "fail";

        var failed = await SignInWithAsync(app, provider, name, subject);
        var account = (await HolderOfAsync(app, name, subject))!;
        var unread = Effects(partition, account);
        SuppliedTrust.Failing.TryRemove(name, out _);
        await SettledAsync(db, account);
        await SweepAsync(app);

        Assert.Contains("Your sign-in couldn't be finished just now, so you weren't signed in.", failed.Page, StringComparison.Ordinal);
        Assert.Equal(0, unread);
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal((true, false), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task The_sweep_writes_nothing_for_a_login_whose_tenant_stopped_vouching_while_it_waited()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        ProvisionedSchemes.FailingOnce[partition] = true;

        await SignInWithAsync(app, provider, name, subject);
        var account = (await HolderOfAsync(app, name, subject))!;
        SuppliedTrust.Domains[name] = [];
        await SettledAsync(db, account);
        await SweepAsync(app);

        Assert.Equal(0, Effects(partition, account));
        Assert.DoesNotContain(await MembersAsync(app, partition), m => m.Subject == account);
        Assert.Equal((false, true), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task A_write_committed_whose_acknowledgement_was_lost_is_acknowledged_though_its_tenant_no_longer_vouches()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);

        await PostgresFixture.ExecuteOnAsync(db.Owner, "revoke update on identity.levee_provisionings from identity;");
        var lost = await SignInWithAsync(app, provider, name, subject);
        await PostgresFixture.ExecuteOnAsync(db.Owner, "grant update on identity.levee_provisionings to identity;");
        var account = (await HolderOfAsync(app, name, subject))!;
        SuppliedTrust.Domains[name] = [];
        var again = await SignInWithAsync(app, provider, name, subject);

        Assert.Contains("Your sign-in couldn't be finished just now", lost.Page, StringComparison.Ordinal);
        Assert.Equal("/", again.Location);
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal((true, false), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task A_login_waiting_in_a_partition_its_scheme_no_longer_provisions_writes_nothing_in_either()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        var elsewhere = "tenant" + Guid.NewGuid().ToString("N")[..12];
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        await FoundedAsync(app, elsewhere);
        ProvisionedSchemes.FailingOnce[partition] = true;

        await SignInWithAsync(app, provider, name, subject);
        var account = (await HolderOfAsync(app, name, subject))!;
        ProvisionedSchemes.Bindings[name] = (elsewhere, true);
        var moved = await SignInWithAsync(app, provider, name, subject);

        Assert.Contains(NotAdmitted, moved.Page, StringComparison.Ordinal);
        Assert.Equal((0, 0), (Effects(partition, account), Effects(elsewhere, account)));
        Assert.Equal((false, true), await RecordAsync(db, account, name));
    }

    [GeneratedRegex("<a href=\"([^\"]*)\">Continue</a>")]
    private static partial Regex ContinueLink();

    /// <summary>How many logins the Logins page marks as waiting on their provisioning.</summary>
    private static int Marks(string page) => page.Split("waiting to be admitted here: it doesn't sign you in yet").Length - 1;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_login_whose_provisioning_waits_is_no_way_in_until_it_commits(bool refused)
    {
        var db = await DatabaseAsync();
        var (first, firstName, firstPartition) = Provisioned();
        var (added, addedName, addedPartition) = Provisioned();
        var (keys, firstSubject, addedSubject, outside) = (Keys(), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Domain());
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, first, added));
        await FoundedAsync(app, firstPartition);
        await FoundedAsync(app, addedPartition);
        using var http = Client(app);
        var signedIn = await SignInWithAsync(http, first, firstName, firstSubject);
        var said = refused ? $"{addedSubject}@{outside}" : At(addedName, addedSubject);
        if (!refused)
        {
            ProvisionedSchemes.FailingOnce[addedPartition] = true;
        }

        string attachedPage;
        using (var add = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", addedName)))
        {
            using var callback = await http.GetAsync(added.Approve(add, addedSubject, said), Ct);
            using var attached = await http.GetAsync(callback.Headers.Location!.ToString().TrimStart('/'), Ct);
            attachedPage = await attached.Content.ReadAsStringAsync(Ct);
        }
        var listed = await http.GetStringAsync("Identity/Account/Logins", Ct);
        var account = (await HolderOfAsync(app, firstName, firstSubject))!;
        var holder = await HolderOfAsync(app, addedName, addedSubject);
        using var kept = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", firstName), ("Key", firstSubject));
        var keptPage = await kept.Content.ReadAsStringAsync(Ct);
        var stillHeld = await HolderOfAsync(app, firstName, firstSubject);
        if (refused)
        {
            SuppliedTrust.Domains[addedName] = [ProvisionedSchemes.Domains[addedName], outside];
        }
        var committed = await SignInWithAsync(app, added, addedName, addedSubject, said);
        var admitted = await http.GetStringAsync("Identity/Account/Logins", Ct);
        using var removed = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", firstName), ("Key", firstSubject));

        Assert.Equal("/", signedIn.Location);
        Assert.Equal(account, holder);
        Assert.Contains(refused ? "login was added, and it isn&#x27;t admitted here, so it doesn&#x27;t sign you in." : "login was added, and couldn&#x27;t be finished just now",
            attachedPage, StringComparison.Ordinal);
        Assert.Equal(1, Marks(listed));
        Assert.Equal(0, Marks(admitted));
        Assert.Contains("This is the only way you have to sign in, so it stays.", keptPage, StringComparison.Ordinal);
        Assert.Equal(account, stillHeld);
        Assert.Equal("/", committed.Location);
        Assert.Equal(1, Effects(addedPartition, account));
        Assert.Null(await HolderOfAsync(app, firstName, firstSubject));
    }

    [Fact]
    public async Task A_login_attached_before_its_scheme_was_provisioned_is_no_way_in_until_its_provisioning_commits()
    {
        var db = await DatabaseAsync();
        var (first, firstName, firstPartition) = Provisioned();
        var (added, addedName, addedPartition) = Provisioned();
        ProvisionedSchemes.Bindings.TryRemove(addedName, out _);
        var (keys, firstSubject, addedSubject) = (Keys(), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, first, added));
        await FoundedAsync(app, firstPartition);
        await FoundedAsync(app, addedPartition);
        using var http = Client(app);
        await SignInWithAsync(http, first, firstName, firstSubject);

        using (var add = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", addedName)))
        {
            using var callback = await http.GetAsync(added.Approve(add, addedSubject, At(addedName, addedSubject)), Ct);
            using var attached = await http.GetAsync(callback.Headers.Location!.ToString().TrimStart('/'), Ct);
        }
        var account = (await HolderOfAsync(app, firstName, firstSubject))!;
        var unrecorded = await RecordAsync(db, account, addedName);
        ProvisionedSchemes.Bindings[addedName] = (addedPartition, true);
        using var kept = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", firstName), ("Key", firstSubject));
        var keptPage = await kept.Content.ReadAsStringAsync(Ct);
        var committed = await SignInWithAsync(app, added, addedName, addedSubject);
        using var removed = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", firstName), ("Key", firstSubject));

        Assert.Null(unrecorded);
        Assert.Contains("This is the only way you have to sign in, so it stays.", keptPage, StringComparison.Ordinal);
        Assert.Equal("/", committed.Location);
        Assert.Equal(1, Effects(addedPartition, account));
        Assert.Null(await HolderOfAsync(app, firstName, firstSubject));
    }

    [Fact]
    public async Task Without_a_trust_declared_a_first_sign_in_is_the_apps_write_to_judge_whatever_address_its_provider_says()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, m => Codes(m
            .ExternalLogins(n => new ReadSuppliedScheme(n), (SuppliedProvider p) => Bound(Scheme(p)), () => new ListedSuppliedSchemes())
            .Provisions(first => new ProvisionMember(first.Partition, first.Subject, first.ProviderKey))), services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, name);
        using var back = await BackAsync(http, provider.Approve(challenged, subject, verified: false));
        var account = (await HolderOfAsync(app, name, subject))!;

        Assert.Equal("/", back.Headers.Location?.ToString());
        Assert.Equal(1, Effects(partition, account));
    }

    [Fact]
    public async Task A_scheme_moved_to_another_partition_while_its_trust_is_read_writes_nothing()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        var elsewhere = "tenant" + Guid.NewGuid().ToString("N")[..12];
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        await FoundedAsync(app, elsewhere);
        SuppliedTrust.Answering[name] = () => ProvisionedSchemes.Bindings[name] = (elsewhere, true);

        var moved = await SignInWithAsync(app, provider, name, subject);
        var account = (await HolderOfAsync(app, name, subject))!;

        Assert.Contains(NotAdmitted, moved.Page, StringComparison.Ordinal);
        Assert.Equal((0, 0), (Effects(partition, account), Effects(elsewhere, account)));
        Assert.Equal((false, true), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task A_write_committed_whose_acknowledgement_was_lost_is_acknowledged_by_the_sweep_though_its_scheme_was_withdrawn()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);

        await PostgresFixture.ExecuteOnAsync(db.Owner, "revoke update on identity.levee_provisionings from identity;");
        await SignInWithAsync(app, provider, name, subject);
        await PostgresFixture.ExecuteOnAsync(db.Owner, "grant update on identity.levee_provisionings to identity;");
        var account = (await HolderOfAsync(app, name, subject))!;
        var lost = await RecordAsync(db, account, name);
        SuppliedSchemes.Answers[name] = null;
        await SettledAsync(db, account);
        await SweepAsync(app);

        Assert.Equal((false, true), lost);
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal((true, false), await RecordAsync(db, account, name));
    }

    [Theory]
    [InlineData(true, "/after", null)]
    [InlineData(false, "/after", "/after")]
    // A return URL only its first characters make local: the link that carries the person on is held to what a browser reads.
    [InlineData(false, "/\t/elsewhere.example", "/")]
    public async Task A_login_confirmed_on_an_account_is_provisioned_only_for_the_address_its_provider_said_at_the_callback(bool vouched, string returnUrl, string? continued)
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned(direct: false);
        var (keys, subject, address) = (Keys(), Guid.NewGuid().ToString("N"), Address());
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        using (var first = Client(app))
        {
            await SendCodeAsync(first, address);
            using var signedUp = await VerifyAsync(first, address);
        }
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, name, returnUrl);
        using var asked = await BackAsync(http, provider.Approve(challenged, subject, vouched ? At(name, subject) : $"{subject}@{Domain()}"));
        using var link = await PostAsync(http, "Identity/Account/ExternalLogin", "Link", ("Nonce", Nonce(await TextAsync(asked))));
        await SendCodeAsync(http, address);
        using var signedIn = await VerifyAsync(http, address);
        using var confirm = await http.GetAsync(signedIn.Headers.Location!.ToString().TrimStart('/'), Ct);
        using var added = await PostAsync(http, "Identity/Account/ExternalLogin", "Confirm", ("Nonce", Nonce(await TextAsync(confirm))));
        var account = await AccountOfAsync(app, address);

        var page = await TextAsync(added);
        Assert.Equal(vouched ? returnUrl : null, added.Headers.Location?.ToString());
        Assert.Equal(!vouched, page.Contains("login was added, and it isn't admitted here, so it doesn't sign you in.", StringComparison.Ordinal));
        Assert.Equal(continued, ContinueLink().Match(page) is { Success: true } next ? next.Groups[1].Value : null);
        Assert.Equal(account, await HolderOfAsync(app, name, subject));
        Assert.Equal(vouched ? 1 : 0, Effects(partition, account));
        Assert.Equal(vouched ? (true, false) : (false, true), await RecordAsync(db, account, name));
    }
}
