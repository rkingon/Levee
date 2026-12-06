using System.Net;
using System.Text.Json;
using Examples.Composition;
using Examples.Contracts;
using Examples.Host;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>What sign-in sends as the system: a code's email, and a guest's work kept for the member it became.</summary>
[Collection(PipelineFixture.Name)]
public sealed class SignInTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal SignIn = new("levee.identity");

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    [Fact]
    public async Task A_code_is_emailed_and_its_send_is_refused_to_anyone_else()
    {
        pipeline.Mail.Answers(HttpStatusCode.Accepted);
        var expires = DateTimeOffset.UtcNow.AddMinutes(10);
        var key = $"sign-in:ada@example.test:{expires.ToUnixTimeMilliseconds()}";

        var sent = await Dispatcher.SendAsync(new SendSignInEmail("ada@example.test", "123456", expires), SignIn, Ct);
        var byPerson = await Dispatcher.SendAsync(new SendSignInEmail("ada@example.test", "123456", expires), new Person($"ada-{Guid.NewGuid():N}"), Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        // To the address the code was asked for, not the platform's account alone.
        var mail = Assert.Single(pipeline.Mail.Sent, s => s.Key == key);
        Assert.Equal("ada@example.test", JsonDocument.Parse(mail.Body).RootElement.GetProperty("to").GetString());
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byPerson.Error!.Kind, byPerson.Error.Code));
    }

    [Fact]
    public async Task A_guests_work_becomes_its_members()
    {
        var guest = new Guest($"guest-{Guid.NewGuid():N}", "");
        var partition = guest.Subject;
        var member = new Person($"ada-{Guid.NewGuid():N}");

        var kept = await Dispatcher.SendAsync(new KeepGuestWork(partition, member.Subject), SignIn, Ct);
        var byGuest = await Dispatcher.SendAsync(new KeepGuestWork(partition, member.Subject), guest with { ScopeKey = partition }, Ct);
        var theirs = await Dispatcher.SendAsync(new MyTenants(), member, Ct);

        Assert.True(kept.IsSuccess, kept.Error?.Message);
        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (byGuest.Error!.Kind, byGuest.Error.Code));
        Assert.Equal([new MyTenant(partition, "owner")], theirs.Value);
    }
}
