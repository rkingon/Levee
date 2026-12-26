using System.Net;
using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests.Declared;

/// <summary>An agent's Acme Drive, connected by an owner's own consent for it: confirmed once the account it reached is the agent's.</summary>
[Collection(PipelineFixture.Shared)]
public sealed class AgentDriveTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private async Task<(string Tenant, Person Owner)> OwnedAsync()
    {
        var (tenant, owner) = ($"acme-{Guid.NewGuid():N}", new Person($"ada-{Guid.NewGuid():N}", "sign-in-1"));
        await using var connection = new NpgsqlConnection(pipeline.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, tenant, owner.Subject, ["owner"], Ct);
        await transaction.CommitAsync(Ct);
        return (tenant, owner);
    }

    /// <summary>An owner's consent for the agent begun, the vendor set to answer for <paramref name="account"/>: the callback the web's mapping hands on.</summary>
    private async Task<OAuthConsentCallback> BeginAsync(string tenant, Guid agent, Guid connection, Person owner, string account)
    {
        pipeline.AgentDriveTokens.AnswersJson(HttpStatusCode.OK, """{"access_token":"a-1","token_type":"bearer","expires_in":3600,"refresh_token":"r-1"}""");
        pipeline.AgentDrive.AnswersJson(HttpStatusCode.OK, $$"""{"id":"{{account}}"}""");
        var begun = await Dispatcher.SendAsync(new ConnectAgentDrive(tenant, agent, connection), owner, Ct);
        Assert.True(begun.IsSuccess, begun.Error?.Message);
        Assert.Equal($"agent:{agent}", begun.Value.Holder);
        // What the web's mapping hands on, once it has checked the browser that began it.
        return new OAuthConsentCallback(begun.Value.Scope, begun.Value.State, $"code-{Guid.NewGuid():N}") { Holder = begun.Value.Holder };
    }

    [Fact]
    public async Task An_owners_consent_for_an_agent_is_confirmed_for_its_account_and_refused_for_another()
    {
        var (tenant, owner) = await OwnedAsync();
        var (agent, connection) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var first = await Dispatcher.SendAsync(new ConsentAgentDrive(await BeginAsync(tenant, agent, connection, owner, "acct-1")), owner, Ct);
        var another = await Dispatcher.SendAsync(new ConsentAgentDrive(await BeginAsync(tenant, agent, connection, owner, "acct-2")), owner, Ct);

        Assert.True(first.IsSuccess, first.Error?.Message);
        Outcomes.Failed(another, ErrorKind.Conflict, "agents.drive_other_account");
        Assert.True(pipeline.AgentDrive.Sent[^1].Carries("Authorization", "Bearer a-1"));
    }

    [Fact]
    public async Task A_held_caller_or_one_naming_no_sign_in_consents_for_no_agent()
    {
        var (tenant, owner) = await OwnedAsync();
        var agent = Guid.CreateVersion7();

        var byAgent = await Dispatcher.SendAsync(new ConnectAgentDrive(tenant, agent, Guid.CreateVersion7()), new AgentCaller(tenant, agent), Ct);
        var signedInNowhere = await Dispatcher.SendAsync(new ConnectAgentDrive(tenant, agent, Guid.CreateVersion7()), new Person(owner.Subject), Ct);

        Outcomes.Failed(byAgent, ErrorKind.Forbidden, LeveeErrors.HolderElsewhere);
        Outcomes.Failed(signedInNowhere, ErrorKind.Forbidden, LeveeErrors.HolderElsewhere);
    }
}
