using System.Net;
using Examples.Application;
using Examples.Contracts;
using Examples.Host;
using Levee;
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
        var wire = new MailWire();
        await using var host = WithWire(wire);
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var mail = new MailDigest(ada.Tenant, "Notes for 2026-11-29", "Hello", $"digest:{ada.Tenant}:2026-11-29");
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var first = await dispatcher.SendAsync(mail, ada, Ct);
        var again = await dispatcher.SendAsync(mail, ada, Ct);

        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Equal([mail.SendId, mail.SendId], wire.Keys);
    }

    [Fact]
    public async Task The_mail_port_outside_an_operation_is_thrown_before_anything_is_sent()
    {
        var wire = new MailWire();
        await using var host = WithWire(wire);
        await using var scope = host.Services.CreateAsyncScope();
        var mailer = scope.ServiceProvider.GetRequiredService<IMailer>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => mailer.SendAsync(new Mail("acme", "Notes", "Hello"), "digest:acme:2026-11-29", Ct));
        Assert.Empty(wire.Keys);
    }

    private WebApplicationFactory<Entry> WithWire(MailWire wire) =>
        pipeline.Host.WithWebHostBuilder(host => host.ConfigureTestServices(services =>
            services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => wire))));

    private sealed class MailWire : HttpMessageHandler
    {
        private readonly List<string?> _keys = [];

        public IReadOnlyList<string?> Keys
        {
            get
            {
                lock (_keys)
                {
                    return [.. _keys];
                }
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_keys)
            {
                _keys.Add(request.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
        }
    }
}
