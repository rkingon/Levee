using Examples.Contracts;
using Examples.Host;
using Examples.Kernel;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>The rest of the catalog: what anyone may read, a member's keys, credit and devices, and the platform's own record.</summary>
[Collection(PipelineFixture.Name)]
public sealed class PlatformReadsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task Anyone_reads_a_player_and_the_trial_on_offer()
    {
        var id = Guid.CreateVersion7();

        var player = await Dispatcher.SendAsync(new GetPlayer(id), new AnonymousPrincipal(), Ct);
        var offer = await Dispatcher.SendAsync(new GetTrialOffer(), new AnonymousPrincipal(), Ct);

        Assert.Equal(new PlayerView(id, "Ada"), player.Value);
        Assert.Equal(14, offer.Value.Days);
    }

    [Fact]
    public async Task A_key_is_issued_once_as_a_secret_of_its_own()
    {
        var ada = NewMember();
        var id = Guid.CreateVersion7();

        var issued = await Dispatcher.SendAsync(new IssueKey(id, ada.Tenant, "ops@acme.test"), ada, Ct);

        Assert.Equal((id, 40), (issued.Value.Id, issued.Value.Key.Length));
    }

    [Fact]
    public async Task A_credit_pull_answers_the_tax_ids_last_four_alone()
    {
        var ada = NewMember();
        Assert.True(TaxId.TryParse("123-45-6789", out var taxId));
        var applicant = Guid.CreateVersion7();

        var pulled = await Dispatcher.SendAsync(new PullCredit(applicant, ada.Tenant, taxId), ada, Ct);

        Assert.Equal(new CreditPulled(applicant, "6789"), pulled.Value);
    }

    [Fact]
    public async Task A_serial_no_device_has_is_unknown()
    {
        var ada = NewMember();
        Assert.True(SerialNumber.TryParse("ABC-123456", out var serial));

        var found = await Dispatcher.SendAsync(new FindDevice(ada.Tenant, serial), ada, Ct);

        Outcomes.Failed(found, ErrorKind.NotFound, "devices.unknown");
    }

    [Fact]
    public async Task A_published_document_is_recorded_by_the_platform()
    {
        var recorded = await Dispatcher.SendAsync(new RecordContentPublished($"page-{Guid.NewGuid():N}", "page"), new SystemPrincipal("cms"), Ct);

        Assert.True(recorded.IsSuccess, recorded.Error?.Message);
    }
}
