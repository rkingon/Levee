using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// A person ending their own account (<see cref="ICallerAccount"/>), through the Host as the runtime role with their own token: with
/// the tenant of one that's theirs in the same write in either order, with none, as a member of other partitions and an
/// organization; the last owner elsewhere, directly or by inheritance, rolling everything back; refused, nothing changed, for
/// every caller that isn't the person themselves, for a schema or grants from before, and for a handler that swallows a failure.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The phone a closer proved, one of their own: no two accounts hold one confirmed.</summary>
    private static string PhoneOf(string subject) => "+1555" + ((uint)subject.GetHashCode(StringComparison.Ordinal) % 10_000_000).ToString("D7", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A row the app keeps after its partition ends (an agreement's signatory), one it removes itself, and Levee's modules' parts.</summary>
    private static string ClosingTables => $"""
        create table close_kept (id uuid primary key, account text not null, phone text not null);
        {LeveeSchema.Isolation("close_kept", "account")}
        {LeveeSchema.KeepAfterEnding("close_kept", "An agreement's signatory is kept for the lender's records.", KeptFor.Days(2555))}
        create table close_rows (id uuid primary key, account text not null);
        {LeveeSchema.Isolation("close_rows", "account")}
        {string.Concat(LeveeSchema.EndingModules.Select(m => $"""
            do $stub$ begin
              if to_regprocedure('levee_partition_end_{m.Module}(text)') is null then
                execute 'create function levee_partition_end_{m.Module}(p_partition text) returns void language plpgsql security definer set search_path = public, pg_temp as $f$ begin perform 1; end $f$';
                execute 'revoke all on function levee_partition_end_{m.Module}(text) from public';
              end if;
            end $stub$;

            """))}
        {LeveeSchema.Grants("app")}
        """;

    private async Task<Database> ClosingDatabaseAsync()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db, ClosingTables);
        return db;
    }

    /// <summary>A person with an account, their phone proved, signed in; their own partition (their subject) founded, with a row of theirs in it.</summary>
    private static async Task<(string Subject, string Token)> CloserAsync(WebApplication app, Database db, HttpClient http, string email, bool tenant = true)
    {
        var subject = await UserAsync(app, email, "Correct-horse-91");
        await OwnerAsync(db, $"""update identity."AspNetUsers" set "PhoneNumber" = '{PhoneOf(subject)}', "PhoneNumberConfirmed" = true where "Id" = '{subject}'""");
        var tokens = await SignInAsync(http, email, "Correct-horse-91");
        if (tenant)
        {
            await MemberAsync(db, subject, subject, "owner");
            await OwnerAsync(db, $"select set_config('levee.platform', 'on', false); insert into close_rows values (gen_random_uuid(), '{subject}')");
        }
        return (subject, tokens.GetProperty("access_token").GetString()!);
    }

    private static Task MemberAsync(Database db, string partition, string subject, string role) =>
        OwnerAsync(db, $"insert into levee_membership (partition, subject, declared_roles) values ('{partition}', '{subject}', array['{role}'])");

    private static Task OrgMemberOfAsync(Database db, string organization, string subject, string role) =>
        OwnerAsync(db, $"insert into levee_parent_membership (parent, subject, declared_roles) values ('{organization}', '{subject}', array['{role}'])");

    /// <summary>Everything the ending changes of <paramref name="subject"/>'s, in one line.</summary>
    private static async Task<string> ClosedStateAsync(Database db, string subject, string account) => (string)(await OwnerScalarAsync(db, $"""
        select concat_ws(' ',
          'memberships=' || coalesce((select string_agg(partition || ':' || array_to_string(declared_roles, '+'), ',' order by partition collate "C") from levee_membership where subject = '{subject}'), ''),
          'orgs=' || coalesce((select string_agg(parent || ':' || array_to_string(declared_roles, '+'), ',' order by parent collate "C") from levee_parent_membership where subject = '{subject}'), ''),
          'ended=' || (select count(*) from levee_subject_ended where subject = '{subject}'),
          'account_ended=' || (select count(*) from identity.levee_account_endings where subject = '{subject}'),
          'tenant_ended=' || (select count(*) from levee_partition_ended where partition = '{account}'),
          'kept=' || (select count(*) from close_kept where account = '{account}'),
          'rows=' || (select count(*) from close_rows where account = '{account}'),
          'places=' || (select count(*) from levee_subject_ending_place))
        """))!;

    private static string Unchanged(string memberships, string orgs = "") =>
        $"memberships={memberships} orgs={orgs} ended=0 account_ended=0 tenant_ended=0 kept=0 rows=1 places=0";

    private static string? CodeOf((HttpStatusCode Status, JsonElement Body) answer) =>
        answer.Body.ValueKind == JsonValueKind.Object && answer.Body.TryGetProperty("code", out var code) ? code.GetString() : null;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_person_closes_their_tenant_and_their_account_in_one_write_in_either_order(bool accountFirst)
    {
        var db = await ClosingDatabaseAsync();
        RecordingProviderEndings.Steps.Clear();
        await using var app = await HostAsync(db, services: s => s.AddScoped<IProviderEndings>(sp => new RecordingProviderEndings(sp.GetRequiredService<AccountEndings>())));
        using var http = Client(app);
        var (ada, token) = await CloserAsync(app, db, http, $"ada.close.{accountFirst}@example.test");

        var closed = await SendAsync(http, "accounts.close_all", new { account = ada, accountFirst }, token);

        Assert.True(closed.Status == HttpStatusCode.OK, closed.Body.ToString());
        Assert.Equal("memberships= orgs= ended=1 account_ended=1 tenant_ended=1 kept=1 rows=0 places=0", await ClosedStateAsync(db, ada, ada));
        // The phone they proved, read in the same write before the account ended, is on the row kept after it.
        Assert.Equal(PhoneOf(ada), await OwnerScalarAsync(db, $"select phone from close_kept where account = '{ada}'"));
        Assert.Contains(ada, ClosedVendors.Disconnected);
        // The finisher ran once the write committed, seeing the ending from the provider's own connection, and erased the account.
        Assert.Equal([$"finish:{ada}:ended=True"], RecordingProviderEndings.Steps.Where(s => s.Contains(ada, StringComparison.Ordinal)));
        Assert.Null(await FindAsync(app, ada));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
    }

    [Fact]
    public async Task A_person_with_no_tenant_of_their_own_ends_their_account_from_a_write_in_no_partition()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (bea, token) = await CloserAsync(app, db, http, "bea.close@example.test", tenant: false);

        var ended = await SendAsync(http, "accounts.end_mine", new { }, token);

        Assert.True(ended.Status == HttpStatusCode.OK, ended.Body.ToString());
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_subject_ended where subject = '{bea}'"));
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from identity.levee_account_endings where subject = '{bea}'"));
        Assert.Null(await FindAsync(app, bea));
    }

    [Fact]
    public async Task A_member_of_other_partitions_and_an_organization_leaves_each_and_every_partition_touched_moves_its_generation()
    {
        var db = await ClosingDatabaseAsync();
        await OrganizationsAsync(db, ("rocket", "acme-org"));
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (cal, token) = await CloserAsync(app, db, http, "cal.close@example.test");
        // A member of another's partition; a co-owner of a third; a member of an organization, whose project another owns.
        await MemberAsync(db, "shared", "owner-of-shared", "owner");
        await MemberAsync(db, "shared", cal, "inviter");
        await MemberAsync(db, "duo", "dee", "owner");
        await MemberAsync(db, "duo", cal, "owner");
        await OrgMemberOfAsync(db, "acme-org", "owner-of-acme", "owner");
        await OrgMemberOfAsync(db, "acme-org", cal, "inviter");
        static string Generation(string partition) => $"select coalesce(sum(writes), 0) from levee_read_generation where partition = '{partition}'";
        var before = (Shared: (decimal)(await OwnerScalarAsync(db, Generation("shared")))!, Duo: (decimal)(await OwnerScalarAsync(db, Generation("duo")))!,
            Every: (decimal)(await OwnerScalarAsync(db, Generation("")))!);

        var closed = await SendAsync(http, "accounts.close_all", new { account = cal }, token);

        Assert.True(closed.Status == HttpStatusCode.OK, closed.Body.ToString());
        Assert.Equal("memberships= orgs= ended=1 account_ended=1 tenant_ended=1 kept=1 rows=0 places=0", await ClosedStateAsync(db, cal, cal));
        Assert.Equal("shared:owner-of-shared,duo:dee,acme-org:owner-of-acme", await OwnerScalarAsync(db, """
            select concat_ws(',', (select string_agg(partition || ':' || subject, ',') from levee_membership where partition = 'shared'),
              (select string_agg(partition || ':' || subject, ',') from levee_membership where partition = 'duo'),
              (select string_agg(parent || ':' || subject, ',') from levee_parent_membership where parent = 'acme-org'))
            """));
        Assert.True((decimal)(await OwnerScalarAsync(db, Generation("shared")))! > before.Shared);
        Assert.True((decimal)(await OwnerScalarAsync(db, Generation("duo")))! > before.Duo);
        Assert.True((decimal)(await OwnerScalarAsync(db, Generation("")))! > before.Every);
    }

    [Fact]
    public async Task The_last_owner_of_another_partition_is_refused_and_everything_rolls_back()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (dan, token) = await CloserAsync(app, db, http, "dan.close@example.test");
        await MemberAsync(db, "solo", dan, "owner");
        await MemberAsync(db, "solo", "ivy", "inviter");

        var closed = await SendAsync(http, "accounts.close_all", new { account = dan }, token);

        Assert.Equal((HttpStatusCode.Conflict, LeveeErrors.LastOwner), (closed.Status, CodeOf(closed)));
        Assert.Equal(Unchanged(string.Join(',', new[] { $"{dan}:owner", "solo:owner" }.Order(StringComparer.Ordinal))), await ClosedStateAsync(db, dan, dan));
        Assert.NotNull(await FindAsync(app, dan));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
    }

    [Fact]
    public async Task Ownership_is_judged_with_what_an_organization_gives_after_every_removal_and_its_last_owner_is_refused()
    {
        var db = await ClosingDatabaseAsync();
        await OrganizationsAsync(db, ("covered", "kept-org"), ("bare", "own-org"));
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (eve, token) = await CloserAsync(app, db, http, "eve.close@example.test", tenant: false);
        using var other = Client(app);
        var (fay, theirs) = await CloserAsync(app, db, other, "fay.close@example.test", tenant: false);
        // Eve owns a project directly, which another's ownership of its organization still covers.
        await MemberAsync(db, "covered", eve, "owner");
        await OrgMemberOfAsync(db, "kept-org", "owner-of-kept", "owner");
        // Fay owns a project directly and its organization alone: both go, so the project and the organization would have none.
        await MemberAsync(db, "bare", fay, "owner");
        await OrgMemberOfAsync(db, "own-org", fay, "owner");
        await OrgMemberOfAsync(db, "own-org", "gus", "inviter");

        var covered = await SendAsync(http, "accounts.end_mine", new { }, token);
        var inherited = await SendAsync(other, "accounts.end_mine", new { }, theirs);

        Assert.True(covered.Status == HttpStatusCode.OK, covered.Body.ToString());
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from levee_membership where subject = '{eve}'"));
        Assert.Equal((HttpStatusCode.Conflict, LeveeErrors.LastOwner), (inherited.Status, CodeOf(inherited)));
        Assert.Equal("bare:owner|own-org:owner|0|0", await OwnerScalarAsync(db, $"""
            select concat_ws('|', (select string_agg(partition || ':' || array_to_string(declared_roles, '+'), ',') from levee_membership where subject = '{fay}'),
              (select string_agg(parent || ':' || array_to_string(declared_roles, '+'), ',') from levee_parent_membership where subject = '{fay}'),
              (select count(*) from levee_subject_ended where subject = '{fay}'), (select count(*) from identity.levee_account_endings where subject = '{fay}'))
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_tenant_under_a_parent_isnt_ended_and_neither_is_the_account_in_either_order(bool accountFirst)
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (gia, token) = await CloserAsync(app, db, http, $"gia.close.{accountFirst}@example.test");
        // A co-owner, so the last-owner judgment can't be what refuses it.
        await MemberAsync(db, gia, "co-owner", "owner");
        await OrganizationsAsync(db, (gia, "holding-org"));

        var closed = await SendAsync(http, "accounts.close_all", new { account = gia, accountFirst }, token);

        Assert.Equal((HttpStatusCode.Conflict, LeveeErrors.PartitionHeld), (closed.Status, CodeOf(closed)));
        Assert.Equal(Unchanged($"{gia}:owner"), await ClosedStateAsync(db, gia, gia));
    }

    [Fact]
    public async Task Every_caller_but_the_person_with_their_own_token_is_refused_and_nothing_changes()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db, m => { m.Passwords(); Guests(m); });
        using var http = Client(app);
        var (hal, token) = await CloserAsync(app, db, http, "hal.close@example.test");
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var client = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret")))
            .GetProperty("access_token").GetString();
        var platform = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "backoffice"), ("client_secret", "backoffice-secret")))
            .GetProperty("access_token").GetString();
        using var visitor = Client(app);
        var guest = Access(await GuestAsync(visitor));
        var restored = new Person(hal);
        Dispatcher.Credit(restored, CredentialKind.Token);
        var confined = new Person(hal);
        Dispatcher.Confine(confined, new WorkScope(hal, ReadOnly: false));

        var answers = new (string Who, HttpStatusCode Status, string? Code, string? Message)[]
        {
            Of("client", await SendAsync(http, "accounts.end_mine", new { }, client)),
            Of("platform", await SendAsync(http, "accounts.end_mine", new { }, platform)),
            Of("guest", await SendAsync(http, "accounts.end_mine", new { }, guest)),
            Of("sent", await SendAsync(http, "accounts.end_mine_sent", new { }, token)),
            Of("assistant", await AssistedAsync(http, token)),
            Of("app-made", await dispatcher.SendAsync(new EndMine(), new Person(hal), Ct)),
            Of("delegate", await dispatcher.SendAsync(new EndMineIn(hal), new Connector(hal, hal, "a-client", new HashSet<string> { "integration" }), Ct)),
            Of("staff", await dispatcher.SendAsync(new EndMine(), new StaffMember(hal, "a-session"), Ct)),
            Of("key", await dispatcher.SendAsync(new EndMineIn("acme:live"), new Integration("a-key", "acme:live", new HashSet<string> { "integration" }), Ct)),
            Of("job", await dispatcher.SendAsync(new EndMine(), restored, Ct)),
            Of("process", await dispatcher.SendAsync(new EndMineIn(hal), confined, Ct)),
        };

        Assert.All(answers, a => Assert.Equal((a.Who, HttpStatusCode.Forbidden, LeveeErrors.AccountPersonOnly), (a.Who, a.Status, a.Code)));
        Assert.Contains("third-party client", answers.Single(a => a.Who == "delegate").Message, StringComparison.Ordinal);
        Assert.Contains("job's or a process's run", answers.Single(a => a.Who == "job").Message, StringComparison.Ordinal);
        Assert.Contains("job's or a process's run", answers.Single(a => a.Who == "process").Message, StringComparison.Ordinal);
        Assert.Contains("from inside another operation", answers.Single(a => a.Who == "sent").Message, StringComparison.Ordinal);
        Assert.Equal(Unchanged($"{hal}:owner"), await ClosedStateAsync(db, hal, hal));
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_subject_ended"));
        // The person themselves, with their own token, still may.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "accounts.close_all", new { account = hal }, token)).Status);
    }

    private static (string, HttpStatusCode, string?, string?) Of(string who, (HttpStatusCode Status, JsonElement Body) answer) =>
        (who, answer.Status, CodeOf(answer), answer.Body.ValueKind == JsonValueKind.Object && answer.Body.TryGetProperty("detail", out var detail) ? detail.GetString() : null);

    private static (string, HttpStatusCode, string?, string?) Of(string who, Result<Unit> answer) =>
        (who, answer.IsSuccess ? HttpStatusCode.OK : answer.Error.Kind == ErrorKind.Forbidden ? HttpStatusCode.Forbidden : HttpStatusCode.InternalServerError,
            answer.Error?.Code, answer.Error?.Message);

    /// <summary>A write sent over the ops route with the person's own token by an assistant, as its wire marks what it sends.</summary>
    private static async Task<(HttpStatusCode, JsonElement)> AssistedAsync(HttpClient http, string token, string operation = "accounts.end_mine", object? input = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"ops/{operation}") { Content = JsonContent.Create(input ?? new { }) };
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.Add(ReportedOrigin.Header, ReportedOrigin.Assistant);
        using var response = await http.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }

    [Fact]
    public async Task A_schema_or_grants_from_before_refuse_the_ending_and_nothing_changes()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (ian, token) = await CloserAsync(app, db, http, "ian.close@example.test");

        await OwnerAsync(db, "revoke execute on function levee_subject_end(text) from app");
        var ungranted = await SendAsync(http, "accounts.close_all", new { account = ian }, token);
        await OwnerAsync(db, LeveeSchema.Grants("app"));
        await OwnerAsync(db, "revoke execute on function levee_identity_account_end(text, uuid) from app");
        var identityUngranted = await SendAsync(http, "accounts.close_all", new { account = ian }, token);
        await OwnerAsync(db, LeveeSchema.Grants("app"));
        await OwnerAsync(db, "revoke delete on identity.levee_consent_requests from identity");
        var providerUngranted = await SendAsync(http, "accounts.close_all", new { account = ian }, token);
        await OwnerAsync(db, LeveeIdentitySetup.Grants("identity"));
        await OwnerAsync(db, "drop function levee_subject_end(text)");
        var older = await SendAsync(http, "accounts.close_all", new { account = ian }, token);

        Assert.True(ungranted.Status == HttpStatusCode.InternalServerError, ungranted.Body.ToString());
        Assert.True(identityUngranted.Status == HttpStatusCode.InternalServerError, identityUngranted.Body.ToString());
        Assert.True(providerUngranted.Status == HttpStatusCode.InternalServerError, providerUngranted.Body.ToString());
        Assert.True(older.Status == HttpStatusCode.InternalServerError, older.Body.ToString());
        Assert.Equal(Unchanged($"{ian}:owner"), await ClosedStateAsync(db, ian, ian));
    }

    [Fact]
    public async Task A_handler_that_swallows_a_failure_commits_nothing_of_the_write_its_tenants_ending_included()
    {
        var db = await ClosingDatabaseAsync();
        RecordingProviderEndings.FailProof = false;
        await using var app = await HostAsync(db, services: s => s.AddScoped<IProviderEndings>(sp => new RecordingProviderEndings(sp.GetRequiredService<AccountEndings>())));
        using var http = Client(app);
        var (jo, token) = await CloserAsync(app, db, http, "jo.close@example.test");
        await MemberAsync(db, "elsewhere", "owner-elsewhere", "owner");
        await MemberAsync(db, "elsewhere", jo, "inviter");

        // The tenant ended first, then the account's readiness refused and caught.
        await OwnerAsync(db, "revoke delete on identity.levee_consent_requests from identity");
        var unready = await SendAsync(http, "accounts.close_all", new { account = jo, @catch = true }, token);
        await OwnerAsync(db, LeveeIdentitySetup.Grants("identity"));
        // The memberships ended, then the provider's proof failing on its own connection, caught.
        RecordingProviderEndings.FailProof = true;
        (HttpStatusCode Status, JsonElement Body) unproved;
        try
        {
            unproved = await SendAsync(http, "accounts.end_mine", new { @catch = true }, token);
        }
        finally
        {
            RecordingProviderEndings.FailProof = false;
        }
        // Core's part alone, no provider's ending beside it: refused as it commits.
        var alone = await SendAsync(http, "accounts.end_memberships_alone", new { }, token);

        Assert.True(unready.Status == HttpStatusCode.InternalServerError, unready.Body.ToString());
        Assert.True(unproved.Status == HttpStatusCode.InternalServerError, unproved.Body.ToString());
        Assert.True(alone.Status == HttpStatusCode.InternalServerError, alone.Body.ToString());
        Assert.Equal(Unchanged(string.Join(',', new[] { "elsewhere:inviter", $"{jo}:owner" }.Order(StringComparer.Ordinal))), await ClosedStateAsync(db, jo, jo));
        // A later grant of theirs is made as ever.
        Assert.True((await app.Services.GetRequiredService<Dispatcher>().SendAsync(new GrantIn("elsewhere", jo, "owner"), new Person("owner-elsewhere"), Ct)).IsSuccess);
    }

    [Fact]
    public async Task The_finisher_runs_only_once_the_write_commits_and_its_failure_leaves_the_answer_and_the_sweep()
    {
        var db = await ClosingDatabaseAsync();
        RecordingProviderEndings.Steps.Clear();
        await using var app = await HostAsync(db, services: s => s.AddScoped<IProviderEndings>(sp => new RecordingProviderEndings(sp.GetRequiredService<AccountEndings>())));
        using var http = Client(app);
        var (kim, token) = await CloserAsync(app, db, http, "kim.close@example.test");
        using var other = Client(app);
        var (lou, theirs) = await CloserAsync(app, db, other, "lou.close@example.test");
        await MemberAsync(db, "lone", kim, "owner");

        var refused = await SendAsync(http, "accounts.close_all", new { account = kim }, token);
        RecordingProviderEndings.FailFinish = true;
        (HttpStatusCode Status, JsonElement Body) closed;
        try
        {
            closed = await SendAsync(other, "accounts.close_all", new { account = lou }, theirs);
        }
        finally
        {
            RecordingProviderEndings.FailFinish = false;
        }

        Assert.Equal(LeveeErrors.LastOwner, CodeOf(refused));
        Assert.DoesNotContain(RecordingProviderEndings.Steps, s => s.Contains(kim, StringComparison.Ordinal));
        Assert.True(closed.Status == HttpStatusCode.OK, closed.Body.ToString());
        Assert.Equal([$"finish:{lou}:ended=True"], RecordingProviderEndings.Steps.Where(s => s.Contains(lou, StringComparison.Ordinal)));
        Assert.NotNull(await FindAsync(app, lou));
        await using (var connection = new Npgsql.NpgsqlConnection(db.Owner))
        {
            await connection.OpenAsync(Ct);
            await AccountEndings.RetryAsync(connection, DateTimeOffset.UtcNow + TimeSpan.FromHours(1), Ct);
        }
        Assert.Null(await FindAsync(app, lou));
    }

    [Fact]
    public async Task An_account_ended_sends_no_write_after_it()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (max, token) = await CloserAsync(app, db, http, "max.close@example.test");

        var sending = await SendAsync(http, "accounts.end_mine", new { sendAfter = true }, token);

        Assert.True(sending.Status == HttpStatusCode.InternalServerError, sending.Body.ToString());
        Assert.Equal(Unchanged($"{max}:owner"), await ClosedStateAsync(db, max, max));
    }
}
