using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.IntegrationTests;

/// <summary>A kept answer sent with a connection's own OAuth client is that connection's alone, in one scope or across scopes.</summary>
public sealed partial class SealedCredentialTests
{
    private async Task<(IHost Host, Dispatcher Dispatcher)> StartKeptAsync()
    {
        await TableAsync();
        var host = Build(more: s =>
        {
            s.AddSingleton(new KeptLedgerSettings(new Uri("https://auth.ledger.test/oauth2/token")));
            s.AddLeveeProvider<KeptLedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"), o => o.RetryDelay = TimeSpan.Zero)
                .AddLeveeConnectionClientCredentials<KeptLedgerSettings, LedgerClient>(k => k.TokenUrl, c => c.ClientId, c => c.Secret, o => o.Connections = 2);
        });
        // Each statement its own balance, in the order the ledger is asked: an answer handed to the wrong connection shows.
        var balance = 0;
        _ledger.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Guid.NewGuid():N}", 3600));
        _ledger.Api = _ => Task.FromResult(LedgerWire.Json(System.Net.HttpStatusCode.OK, $$"""{"balance":{{Interlocked.Increment(ref balance)}}}"""));
        return (host, host.Services.GetRequiredService<Dispatcher>());
    }

    private static (string Tenant, Member Member) Tenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_connections_own_clients_in_one_scope_each_keep_their_own_answer(bool shared)
    {
        var (host, dispatcher) = await StartKeptAsync();
        using var _ = host;
        var (tenant, ada) = Tenant();
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await dispatcher.SendAsync(new ConnectLedger(first, tenant, "client-a", "secret-a"), ada, Ct);
        await dispatcher.SendAsync(new ConnectLedger(second, tenant, "client-b", "secret-b"), ada, Ct);

        var a = await dispatcher.SendAsync(new ReadKeptLedgerStatement(tenant, first, shared), ada, Ct);
        var b = await dispatcher.SendAsync(new ReadKeptLedgerStatement(tenant, second, shared), ada, Ct);
        var (calls, exchanges) = (_ledger.Calls.Count(), _ledger.Exchanges.Count());
        var again = await dispatcher.SendAsync(new ReadKeptLedgerStatement(tenant, first, shared), ada, Ct);

        Assert.Equal((1m, 2m, 1m), (a.Value, b.Value, again.Value));
        Assert.Equal((2, 2), (calls, exchanges));
        Assert.Equal((calls, exchanges), (_ledger.Calls.Count(), _ledger.Exchanges.Count()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_tenants_connections_own_clients_each_keep_their_own_answer(bool shared)
    {
        var (host, dispatcher) = await StartKeptAsync();
        using var _ = host;
        var ((acme, ada), (globex, grace)) = (Tenant(), Tenant());
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await dispatcher.SendAsync(new ConnectLedger(first, acme, "client-c", "secret-c"), ada, Ct);
        await dispatcher.SendAsync(new ConnectLedger(second, globex, "client-d", "secret-d"), grace, Ct);

        var a = await dispatcher.SendAsync(new ReadKeptLedgerStatement(acme, first, shared), ada, Ct);
        var b = await dispatcher.SendAsync(new ReadKeptLedgerStatement(globex, second, shared), grace, Ct);
        var (calls, exchanges) = (_ledger.Calls.Count(), _ledger.Exchanges.Count());
        var again = await dispatcher.SendAsync(new ReadKeptLedgerStatement(globex, second, shared), grace, Ct);

        Assert.Equal((1m, 2m, 2m), (a.Value, b.Value, again.Value));
        Assert.Equal((2, 2), (calls, exchanges));
        Assert.Equal((calls, exchanges), (_ledger.Calls.Count(), _ledger.Exchanges.Count()));
    }
}
