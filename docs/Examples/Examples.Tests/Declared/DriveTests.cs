using System.Net;
using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>A member's Acme Drive, by their consent: the code exchanged once, for the attempt its browser began, and sent with after.</summary>
[Collection(PipelineFixture.Shared)]
public sealed class DriveTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    // begin-snippet: consent-test
    [Fact]
    public async Task A_consent_is_exchanged_once_and_its_grant_sent_with()
    {
        var ada = NewMember();
        var (connection, attempt) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        pipeline.DriveTokens.AnswersJson(HttpStatusCode.OK, """{"access_token":"a-1","token_type":"bearer","expires_in":3600,"refresh_token":"r-1"}""");
        pipeline.Drive.AnswersJson(HttpStatusCode.OK, """{"count":3}""");

        var started = await Dispatcher.SendAsync(new ConnectDrive(connection, ada.Tenant, attempt), ada, Ct);
        var consented = await Dispatcher.SendAsync(new ConsentDrive(connection, ada.Tenant, attempt, "code-1", "verifier-1"), ada, Ct);
        var again = await Dispatcher.SendAsync(new ConsentDrive(connection, ada.Tenant, attempt, "code-1", "verifier-1"), ada, Ct);
        var files = await Dispatcher.SendAsync(new CountDriveFiles(connection, ada.Tenant), ada, Ct);

        Assert.True(started.IsSuccess, started.Error?.Message);
        Assert.True(consented.IsSuccess, consented.Error?.Message);
        Outcomes.Failed(again, ErrorKind.NotFound, "drive.unknown_attempt");
        Assert.Equal(3, files.Value);
        Assert.Single(pipeline.DriveTokens.Sent, s => s.Body.Contains("code=code-1", StringComparison.Ordinal) && s.Body.Contains("code_verifier=verifier-1", StringComparison.Ordinal));
        Assert.True(pipeline.Drive.Sent[^1].Carries("Authorization", "Bearer a-1"));
    }
    // end-snippet

    [Fact]
    public async Task A_disconnected_drive_is_sent_nothing_and_an_unknown_one_is_named()
    {
        var ada = NewMember();
        var connection = Guid.CreateVersion7();
        await Dispatcher.SendAsync(new ConnectDrive(connection, ada.Tenant, Guid.CreateVersion7()), ada, Ct);

        var disconnected = await Dispatcher.SendAsync(new DisconnectDrive(connection, ada.Tenant), ada, Ct);
        var unconsented = await Dispatcher.SendAsync(new CountDriveFiles(connection, ada.Tenant), ada, Ct);
        var unknown = await Dispatcher.SendAsync(new CountDriveFiles(Guid.CreateVersion7(), ada.Tenant), ada, Ct);
        var unknownDisconnect = await Dispatcher.SendAsync(new DisconnectDrive(Guid.CreateVersion7(), ada.Tenant), ada, Ct);
        // Another member of the tenant reaches none of it.
        var grace = new Member("grace", ada.Tenant);
        var theirs = await Dispatcher.SendAsync(new ConnectDrive(connection, ada.Tenant, Guid.CreateVersion7()), grace, Ct);
        var theirFiles = await Dispatcher.SendAsync(new CountDriveFiles(connection, ada.Tenant), grace, Ct);

        Assert.True(disconnected.IsSuccess, disconnected.Error?.Message);
        Outcomes.Failed(unconsented, ErrorKind.Forbidden, LeveeErrors.ProviderConsentRequired);
        Outcomes.Failed(unknown, ErrorKind.NotFound, "drive.unknown_connection");
        Outcomes.Failed(unknownDisconnect, ErrorKind.NotFound, "drive.unknown_connection");
        Outcomes.Failed(theirs, ErrorKind.NotFound, "drive.unknown_connection");
        Outcomes.Failed(theirFiles, ErrorKind.NotFound, "drive.unknown_connection");
    }
}
