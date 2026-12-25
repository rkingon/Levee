using System.Net;
using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>A member's Acme Drive, by their consent: begun by Levee, its callback finished once, as the member who began it, and sent with after.</summary>
[Collection(PipelineFixture.Shared)]
public sealed class DriveTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    // begin-snippet: consent-test
    [Fact]
    public async Task A_consent_begun_is_finished_once_and_its_grant_sent_with()
    {
        var ada = NewMember();
        var connection = Guid.CreateVersion7();
        pipeline.DriveTokens.AnswersJson(HttpStatusCode.OK, """{"access_token":"a-1","token_type":"bearer","expires_in":3600,"refresh_token":"r-1"}""");
        pipeline.Drive.AnswersJson(HttpStatusCode.OK, """{"count":3}""");

        var begun = await Dispatcher.SendAsync(new ConnectDrive(connection, ada.Tenant), ada, Ct);
        // What the web's mapping hands on, once it has checked the browser that began it.
        var callback = new OAuthConsentCallback(begun.Value.Scope, begun.Value.State, $"code-{Guid.NewGuid():N}");
        var consented = await Dispatcher.SendAsync(new ConsentDrive(callback), ada, Ct);
        var again = await Dispatcher.SendAsync(new ConsentDrive(callback), ada, Ct);
        var files = await Dispatcher.SendAsync(new CountDriveFiles(connection, ada.Tenant), ada, Ct);

        Assert.True(consented.IsSuccess, consented.Error?.Message);
        Assert.StartsWith("https://auth.acme.example/oauth/authorize?response_type=code&client_id=levee-examples", begun.Value.Authorize.AbsoluteUri, StringComparison.Ordinal);
        Outcomes.Failed(again, ErrorKind.NotFound, LeveeErrors.ProviderConsentUnknown);
        Assert.Equal(3, files.Value);
        Assert.Single(pipeline.DriveTokens.Sent, s => s.Body.Contains($"code={callback.Code}", StringComparison.Ordinal) && s.Body.Contains("code_verifier=", StringComparison.Ordinal));
        Assert.True(pipeline.Drive.Sent[^1].Carries("Authorization", "Bearer a-1"));
    }
    // end-snippet

    // begin-snippet: observed-events-test
    [Fact]
    public async Task A_drives_send_is_observed_as_an_attempt_under_the_member_who_counted()
    {
        var ada = NewMember();
        var connection = Guid.CreateVersion7();
        pipeline.DriveTokens.AnswersJson(HttpStatusCode.OK, """{"access_token":"a-1","token_type":"bearer","expires_in":3600,"refresh_token":"r-1"}""");
        pipeline.Drive.AnswersJson(HttpStatusCode.OK, """{"count":3}""");
        var begun = await Dispatcher.SendAsync(new ConnectDrive(connection, ada.Tenant), ada, Ct);
        var consented = await Dispatcher.SendAsync(new ConsentDrive(new OAuthConsentCallback(begun.Value.Scope, begun.Value.State, $"code-{Guid.NewGuid():N}")), ada, Ct);
        Assert.True(consented.IsSuccess, consented.Error?.Message);

        await Dispatcher.SendAsync(new CountDriveFiles(connection, ada.Tenant), ada, Ct);

        // This test's tenant alone: every test on the pipeline shares the capture.
        var attempt = await pipeline.Observed.WaitForAsync("provider.attempt", e => e.Scope == ada.Tenant && e.Operation == "drive.files", Ct);
        Assert.Equal(("ada", "acme_drive", "2xx"), (attempt.Subject, attempt.Provider?.Name, attempt.Provider?.Outcome));
    }
    // end-snippet

    // begin-snippet: grant-store-fault-test
    [Fact]
    public async Task A_drive_whose_grant_store_doesnt_answer_is_unavailable_and_sends_nothing()
    {
        var ada = NewMember();
        var connection = Guid.CreateVersion7();
        pipeline.DriveTokens.AnswersJson(HttpStatusCode.OK, """{"access_token":"a-1","token_type":"bearer","expires_in":3600,"refresh_token":"r-1"}""");
        var begun = await Dispatcher.SendAsync(new ConnectDrive(connection, ada.Tenant), ada, Ct);
        Assert.True((await Dispatcher.SendAsync(new ConsentDrive(new OAuthConsentCallback(begun.Value.Scope, begun.Value.State, "code-ada")), ada, Ct)).IsSuccess);
        var sent = pipeline.Drive.Sent.Count;

        // The store fails for this test's tenant alone, until the fault is disposed: every other test's sends go on.
        using var store = pipeline.GrantStore.Fail(ada.Tenant);

        var files = await Dispatcher.SendAsync(new CountDriveFiles(connection, ada.Tenant), ada, Ct);

        Outcomes.Failed(files, ErrorKind.Unavailable, LeveeErrors.StoreUnavailable);
        Assert.Equal(sent, pipeline.Drive.Sent.Count);
    }
    // end-snippet

    [Fact]
    public async Task Another_members_callback_finishes_nothing_and_a_disconnected_drive_is_sent_nothing()
    {
        var ada = NewMember();
        var connection = Guid.CreateVersion7();
        var begun = await Dispatcher.SendAsync(new ConnectDrive(connection, ada.Tenant), ada, Ct);
        var grace = new Member("grace", ada.Tenant);

        var theirs = await Dispatcher.SendAsync(new ConsentDrive(new OAuthConsentCallback(ada.Tenant, begun.Value.State, "code-grace")), grace, Ct);
        var theirConnect = await Dispatcher.SendAsync(new ConnectDrive(connection, ada.Tenant), grace, Ct);
        var theirFiles = await Dispatcher.SendAsync(new CountDriveFiles(connection, ada.Tenant), grace, Ct);
        var disconnected = await Dispatcher.SendAsync(new DisconnectDrive(connection, ada.Tenant), ada, Ct);
        var afterDisconnect = await Dispatcher.SendAsync(new ConsentDrive(new OAuthConsentCallback(ada.Tenant, begun.Value.State, "code-ada")), ada, Ct);
        var unconsented = await Dispatcher.SendAsync(new CountDriveFiles(connection, ada.Tenant), ada, Ct);
        var unknown = await Dispatcher.SendAsync(new CountDriveFiles(Guid.CreateVersion7(), ada.Tenant), ada, Ct);
        var unknownDisconnect = await Dispatcher.SendAsync(new DisconnectDrive(Guid.CreateVersion7(), ada.Tenant), ada, Ct);

        Outcomes.Failed(theirs, ErrorKind.NotFound, LeveeErrors.ProviderConsentUnknown);
        Outcomes.Failed(theirConnect, ErrorKind.NotFound, "drive.unknown_connection");
        Outcomes.Failed(theirFiles, ErrorKind.NotFound, "drive.unknown_connection");
        Assert.True(disconnected.IsSuccess, disconnected.Error?.Message);
        Outcomes.Failed(afterDisconnect, ErrorKind.NotFound, LeveeErrors.ProviderConsentUnknown);
        Outcomes.Failed(unconsented, ErrorKind.Forbidden, LeveeErrors.ProviderConsentRequired);
        Outcomes.Failed(unknown, ErrorKind.NotFound, "drive.unknown_connection");
        Outcomes.Failed(unknownDisconnect, ErrorKind.NotFound, "drive.unknown_connection");
    }
}
