using System.Net;
using Examples.Application;
using Examples.Contracts;
using Examples.Host;
using Levee;
using Levee.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>
/// The digest's mail, as Jobs & processes shows it: sent from the step's own External operation through the keyed provider,
/// over a fake of the vendor's wire, the same key however often the step runs. The mail port called outside an operation, as a
/// step would call it directly, is thrown before anything is sent.
/// </summary>
[Collection(PipelineFixture.Name)]
public sealed class DigestMailTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_steps_operation_sends_the_same_key_on_every_run()
    {
        var (host, wire) = WithWire();
        await using var _ = host;
        wire.Answers(HttpStatusCode.Accepted).Answers(HttpStatusCode.Accepted);
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var mail = new MailDigest(ada.Tenant, "Notes for 2026-11-29", "Hello", $"digest:{ada.Tenant}:2026-11-29");
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = await dispatcher.SendAsync(mail, ada, Ct);
        var again = await dispatcher.SendAsync(mail, ada, Ct);

        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Equal([mail.SendId, mail.SendId], wire.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task The_mail_port_outside_an_operation_is_thrown_before_anything_is_sent()
    {
        var (host, wire) = WithWire();
        await using var _ = host;
        await using var scope = host.Services.CreateAsyncScope();
        var mailer = scope.ServiceProvider.GetRequiredService<IMailer>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => mailer.SendAsync(new Mail("acme", "Notes", "Hello"), "digest:acme:2026-11-29", Ct));
        Assert.Empty(wire.Sent);
    }

    // The Host's own composition, its mail vendor's wire faked: made as the Host is, so the wire is the one it composed.
    private (WebApplicationFactory<Entry> Host, VendorWire Wire) WithWire()
    {
        VendorWire? wire = null;
        var host = pipeline.Host.WithWebHostBuilder(host => host.ConfigureTestServices(services => wire = services.AddLeveeVendorWire("acme_mail")));
        _ = host.Services;
        return (host, wire!);
    }
}
