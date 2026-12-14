using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

[Collection(PipelineFixture.Shared)]
public sealed class AcmeChatTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    // begin-snippet: held-socket-test
    [Fact]
    public async Task A_message_Acme_pushes_is_kept_as_the_tenants_connection_before_its_acknowledged()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var connection = Guid.CreateVersion7();
        Assert.True((await Dispatcher.SendAsync(new ConnectAcme(connection, ada.Tenant, "acct-1", "key-1"), ada, Ct)).IsSuccess);

        // One holder's term, held by the test: the adapter connects to the fake as it would to Acme, and the test plays Acme.
        using var term = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var holding = pipeline.Chat.HoldAsync("acme-chat", connection, term.Token);
        var acme = await pipeline.Chat.ConnectedAsync(Ct);
        Assert.Equal("Bearer key-1", acme.Header("Authorization"));
        var note = Guid.CreateVersion7();
        await acme.SendAsync($$$"""{"envelope_id":"env-1","event_id":"evt-1","payload":{"note":"{{{note}}}","text":"Hello"}}""", Ct);

        // Acknowledged only once it's kept: then processed on the Host's worker, as the tenant's connection.
        Assert.Equal("""{"envelope_id":"env-1"}""", await acme.ReceiveAsync(Ct));
        await term.CancelAsync();
        Assert.Equal(InboundHoldEnd.Ended, await holding);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!(await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).IsSuccess && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal("Hello", (await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).Value.Text);
    }
    // end-snippet
}
