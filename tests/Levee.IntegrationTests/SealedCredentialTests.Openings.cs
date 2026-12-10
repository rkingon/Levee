using System.Collections.Concurrent;
using System.Text;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>A sealed credential's open answered as the send's declared failure, HTTP Basic, and every opening told.</summary>
public sealed partial class SealedCredentialTests
{
    [Theory]
    [InlineData("")]
    [InlineData("Bearer")]
    [InlineData("Header")]
    [InlineData("Basic")]
    public async Task Each_form_answers_a_credential_that_wont_open_unreadable_and_one_whose_key_is_out_of_reach_unavailable_nothing_sent(string form)
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var (from, to) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await dispatcher.SendAsync(new ConnectMeter(from, tenant, "acct-20", "key-20"), ada, Ct);
        await dispatcher.SendAsync(new ConnectMeter(to, tenant, "acct-21", "key-21"), ada, Ct);
        await postgres.ExecuteAsync($"update {MeterConnectionsDb.Table} t set key = f.key from {MeterConnectionsDb.Table} f where f.id = '{from}' and t.id = '{to}'");

        var copied = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", to, Member: form), ada, Ct);
        Keys.Unreachable = true;
        var down = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", from, Member: form), ada, Ct);

        Assert.Equal((LeveeErrors.ProviderCredentialUnreadable, ErrorKind.Forbidden, false), (copied.Error?.Code, copied.Error?.Kind, copied.Error?.Transient));
        Assert.Equal((LeveeErrors.ProviderCredentialUnavailable, ErrorKind.Unavailable, true), (down.Error?.Code, down.Error?.Kind, down.Error?.Transient));
        Assert.Empty(_wire.Sent);
        Assert.Equal(0, await SendsAsync(tenant));
        Assert.Equal([CredentialOpened.Unreadable, CredentialOpened.Unavailable], (await _heard.AtLeastAsync(2)).Select(o => o.Outcome).Order());
    }

    [Fact]
    public async Task A_connections_own_client_that_wont_open_or_whose_key_is_out_of_reach_is_answered_before_any_token_is_had()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var (from, to) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await dispatcher.SendAsync(new ConnectLedger(from, tenant, "client-g", "secret-g"), ada, Ct);
        await dispatcher.SendAsync(new ConnectLedger(to, tenant, "client-h", "secret-h"), ada, Ct);
        await postgres.ExecuteAsync($"update {MeterConnectionsDb.LedgerTable} t set client = f.client from {MeterConnectionsDb.LedgerTable} f where f.id = '{from}' and t.id = '{to}'");

        var copied = await dispatcher.SendAsync(new ReadLedgerStatement(tenant, to), ada, Ct);
        Keys.Unreachable = true;
        var down = await dispatcher.SendAsync(new ReadLedgerStatement(tenant, from), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, copied.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderCredentialUnavailable, down.Error?.Code);
        Assert.Empty(_ledger.Sent);
        Assert.Equal(0, await SendsAsync(tenant));
        Assert.Equal([CredentialOpened.Unreadable, CredentialOpened.Unavailable], (await _heard.AtLeastAsync(2)).Select(o => o.Outcome).Order());
    }

    [Fact]
    public async Task A_warm_token_isnt_sent_while_its_connections_key_is_out_of_reach()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        await dispatcher.SendAsync(new ConnectLedger(id, tenant, "client-i", "secret-i"), ada, Ct);
        await dispatcher.SendAsync(new ReadLedgerStatement(tenant, id), ada, Ct);
        Keys.Unreachable = true;

        var read = await dispatcher.SendAsync(new ReadLedgerStatement(tenant, id), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnavailable, read.Error?.Code);
        Assert.Single(_ledger.Exchanges);
        Assert.Single(_ledger.Calls);
        Assert.Equal(1, await SendsAsync(tenant));
        Assert.Equal([CredentialOpened.Opened, CredentialOpened.Unavailable], (await _heard.AtLeastAsync(2)).Select(o => o.Outcome).Order());
    }

    [Fact]
    public async Task Basic_is_its_members_joined_by_a_colon_as_utf8_in_base64_built_as_its_sent_and_never_told()
    {
        using var heard = new SpansHeard();
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        _wire.Answers("p-1", 3m);
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-22", "pä:ss-mark"), ada, Ct);

        var read = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id, Member: "Basic"), ada, Ct);

        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("acct-22:pä:ss-mark"));
        Assert.Equal(3m, read.Value);
        Assert.Equal($"Basic {encoded}", Assert.Single(_wire.Authorizations));
        Assert.NotEmpty(heard.Told);
        var told = _logs.Entries.Select(e => $"{e.Message} {e.Exception}").Concat(heard.Told).Concat((await _heard.AtLeastAsync(1)).Select(o => o.ToString()));
        Assert.All(told, t => Assert.DoesNotContain("ss-mark", t, StringComparison.Ordinal));
        Assert.All(told, t => Assert.DoesNotContain(encoded, t, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Basic", "acct:23", "key-23")]
    [InlineData("Basic", "acct-24", "key\u000124")]
    [InlineData("Header", "acct-25", "key-25\r\nX-Injected: 1")]
    [InlineData("Bearer", "acct-26", "key-26\n")]
    [InlineData("", "acct-27", " ")]
    [InlineData("Path", "acct-28", "..")]
    [InlineData("Path", "acct-29", ".")]
    public async Task A_credential_that_opens_to_what_the_wire_cant_carry_is_unreadable_once_and_nothing_is_recorded_or_sent(string form, string account, string key)
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, account, key), ada, Ct);

        var read = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id, Member: form), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, read.Error?.Code);
        Assert.Empty(_wire.Sent);
        Assert.Equal(0, await SendsAsync(tenant));
        await Task.Delay(200, Ct);
        Assert.Equal(CredentialOpened.Unreadable, Assert.Single(await _heard.AtLeastAsync(1)).Outcome);
    }

    [Fact]
    public async Task A_credential_opened_then_refused_as_a_bug_is_still_told_and_nothing_is_sent()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-34", $"public.{MeterConnectionsDb.Table}/{id:D}"), ada, Ct);

        var read = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id, Member: "Header"), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, read.Error?.Code);
        Refused("A credential's connection is named by the credential itself");
        Assert.Empty(_wire.Sent);
        await Task.Delay(200, Ct);
        Assert.Equal(CredentialOpened.Unreadable, Assert.Single(await _heard.AtLeastAsync(1)).Outcome);
    }

    [Fact]
    public async Task A_tab_inside_a_headers_value_is_sent()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        _wire.Answers("p-1", 1m);
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-30", "key\t30"), ada, Ct);

        var read = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id, Member: "Header"), ada, Ct);

        Assert.Equal(1m, read.Value);
        Assert.Equal("key\t30", Assert.Single(_wire.Accounts).Key);
    }

    [Fact]
    public async Task Each_opening_is_told_its_row_its_send_and_who_and_a_hook_that_throws_or_waits_doesnt_hold_the_send()
    {
        var gate = new TaskCompletionSource();
        var (host, dispatcher, tenant, ada) = await StartAsync(more: s => s.AddSingleton<ICredentialOpenings, ThrowingOpenings>());
        using var _ = host;
        var id = Guid.CreateVersion7();
        _wire.Answers("p-1", 2m);
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-31", "key-31"), ada, Ct);
        _heard.Then = (_, _) => gate.Task;

        var read = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id), ada, Ct);
        var opening = Assert.Single(await _heard.AtLeastAsync(1));
        gate.SetResult();

        Assert.Equal(2m, read.Value);
        Assert.Equal((typeof(MeterConnection), "public", MeterConnectionsDb.Table, id, "key", CredentialOpened.Opened),
            (opening.Root, opening.Schema, opening.Table, opening.Key, opening.Column, opening.Outcome));
        Assert.Equal($"public.{MeterConnectionsDb.Table}/{id:D}", opening.Connection);
        Assert.Equal(("probe.meter_read_with", tenant, ada, "metered", "reading", null),
            (opening.Operation?.Name, opening.Scope?.Key, opening.Caller, opening.Provider, opening.Action, opening.Source));
        await WaitForAsync(() => _logs.Entries.Any(e => e.Message.Contains("ThrowingOpenings", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_exchanges_second_credential_that_wont_open_answers_the_call_after_one_billed_refusal_and_the_one_refused_opens_nowhere_else()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await dispatcher.SendAsync(new ConnectMeter(first, tenant, "acct-32", "key-32"), ada, Ct);
        await dispatcher.SendAsync(new ConnectMeter(second, tenant, "acct-33", "key-33"), ada, Ct);
        await postgres.ExecuteAsync($"update {MeterConnectionsDb.Table} t set key = f.key from {MeterConnectionsDb.Table} f where f.id = '{first}' and t.id = '{second}'");
        _wire.Then(_ => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)));
        ReadMeterExchangedTwiceHandler.Refused = null;

        var read = await dispatcher.SendAsync(new ReadMeterExchangedTwice(tenant, "p-1", first, second), ada, Ct);
        var kept = await dispatcher.SendAsync(new ReadMeterRefused(tenant, "p-1"), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, read.Error?.Code);
        Assert.Single(_wire.Sent);
        Assert.Equal(1, await SendsAsync(tenant));
        Assert.Equal($"{LeveeErrors.ProviderCredentialRefused}|none", await postgres.TextAsync(
            "select coalesce(failure, '-') || '|' || coalesce(retry_of::text, 'none') from levee_billed_send where scope = $1", tenant));
        Assert.Equal(LeveeErrors.Internal, kept.Error?.Code);
        Refused("outside the operation that loaded it");
        Assert.Single(_wire.Sent);
    }

    private async Task<(Microsoft.Extensions.Hosting.IHost Host, Dispatcher Dispatcher, string Tenant, Member Member)> StartAsync(Action<IServiceCollection> more)
    {
        await TableAsync();
        var host = Build(more: more);
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (host, host.Services.GetRequiredService<Dispatcher>(), tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task WaitForAsync(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "Not seen in time.");
            await Task.Delay(20, Ct);
        }
    }

    private sealed class ThrowingOpenings : ICredentialOpenings
    {
        public Task OpenedAsync(CredentialOpening opening, CancellationToken ct) => throw new InvalidOperationException("The openings' store is down.");
    }

    /// <summary>
    /// Every span's tags and events' tags, as they were told, under a root of the test's own, current in its flow from here: tests
    /// run at once, so it keeps only its own trace's.
    /// </summary>
    private sealed class SpansHeard : IDisposable
    {
        private readonly System.Diagnostics.Activity _root = Traced.Root();
        private readonly System.Diagnostics.ActivityListener _listener;
        private readonly ConcurrentQueue<string> _told = new();

        public SpansHeard()
        {
            var trace = _root.TraceId;
            _listener = new()
            {
                ShouldListenTo = _ => true,
                Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = a =>
                {
                    if (a.TraceId != trace)
                    {
                        return;
                    }
                    foreach (var tag in a.TagObjects)
                    {
                        _told.Enqueue($"{tag.Value}");
                    }
                    foreach (var tag in a.Events.SelectMany(e => e.Tags))
                    {
                        _told.Enqueue($"{tag.Value}");
                    }
                },
            };
            System.Diagnostics.ActivitySource.AddActivityListener(_listener);
        }

        public IEnumerable<string> Told => _told;

        public void Dispose()
        {
            _root.Stop();
            _listener.Dispose();
        }
    }
}

/// <summary>Every credential opening Levee tells, kept in order; <see cref="Then"/> runs as each is told.</summary>
internal sealed class OpeningsHeard : ICredentialOpenings
{
    private readonly ConcurrentQueue<CredentialOpening> _heard = new();

    public Func<CredentialOpening, CancellationToken, Task>? Then { get; set; }

    public async Task OpenedAsync(CredentialOpening opening, CancellationToken ct)
    {
        _heard.Enqueue(opening);
        if (Then is { } then)
        {
            await then(opening, ct);
        }
    }

    /// <summary>What's been told, once at least <paramref name="count"/> have been: they're told off the send's path.</summary>
    public async Task<IReadOnlyList<CredentialOpening>> AtLeastAsync(int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_heard.Count < count && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        return [.. _heard];
    }
}
