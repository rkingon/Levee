using System.Net;
using Examples.Contracts;
using Examples.Composition;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>What a note's writes queue, and the jobs' own operations sent as their job would send them.</summary>
[Collection(PipelineFixture.Shared)]
public sealed class NoteJobsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task A_posted_note_is_written_and_read_back()
    {
        var ada = NewMember();
        var id = Guid.CreateVersion7();

        var posted = await Dispatcher.SendAsync(new PostNote(id, ada.Tenant, "Hello"), ada, Ct);
        var read = await Dispatcher.SendAsync(new GetNote(id, ada.Tenant), ada, Ct);

        Assert.Equal((id, "Hello"), (posted.Value.Id, posted.Value.Text));
        Assert.Equal(posted.Value, read.Value);
    }

    [Fact]
    public async Task A_reminder_is_scheduled_for_the_morning_not_mailed_now()
    {
        var ada = NewMember();
        var note = Guid.CreateVersion7();

        var scheduled = await Dispatcher.SendAsync(new ScheduleReminder(note, ada.Tenant), ada, Ct);

        Assert.True(scheduled.IsSuccess, scheduled.Error?.Message);
        Assert.DoesNotContain(pipeline.Mail.Sent, s => s.SendId == $"note-reminder:{note}");
    }

    [Fact]
    public async Task A_reminder_called_off_is_cancelled_with_the_write()
    {
        var ada = NewMember();
        var note = Guid.CreateVersion7();
        Assert.True((await Dispatcher.SendAsync(new ScheduleReminder(note, ada.Tenant), ada, Ct)).IsSuccess);

        var calledOff = await Dispatcher.SendAsync(new CallOffReminder(note, ada.Tenant), ada, Ct);
        var again = await Dispatcher.SendAsync(new CallOffReminder(note, ada.Tenant), ada, Ct);

        Assert.True(calledOff.IsSuccess && again.IsSuccess, calledOff.Error?.Message ?? again.Error?.Message);
        Assert.Equal(1L, await Owner.RunAsync(pipeline,
            $"select count(*) from oxbow_job j join reminders r on r.\"Job\" = j.id where r.\"Id\" = '{note}' and r.\"CalledOff\" and j.state = 'cancelled'", Ct));
    }

    [Fact]
    public async Task Followers_of_a_note_thats_gone_are_mailed_nothing()
    {
        var ada = NewMember();
        var note = Guid.CreateVersion7();

        var notified = await Dispatcher.SendAsync(new NotifyFollowers(note, ada.Tenant, $"note-posted:{note}"), ada, Ct);
        var reminded = await Dispatcher.SendAsync(new RemindFollowers(note, ada.Tenant, $"note-reminder:{note}"), ada, Ct);

        Assert.True(notified.IsSuccess && reminded.IsSuccess);
        Assert.DoesNotContain(pipeline.Mail.Sent, s => s.SendId is { } key && key.EndsWith(note.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_reminder_that_didnt_go_out_is_recorded_as_a_note()
    {
        var ada = NewMember();

        var recorded = await Dispatcher.SendAsync(new RecordReminderFailed(Guid.CreateVersion7(), ada.Tenant, JobEnd.DeadlinePassed, "job.deadline_passed", MayHaveReached: false), ada, Ct);
        var notes = await Dispatcher.SendAsync(new ListNotes(ada.Tenant), ada, Ct);

        Assert.True(recorded.IsSuccess, recorded.Error?.Message);
        Assert.Equal("The reminder wasn't mailed (DeadlinePassed, job.deadline_passed).", Assert.Single(notes.Value).Text);
    }

    [Fact]
    public async Task A_restores_attempt_is_recorded_by_the_platform()
    {
        var tenant = $"acme-{Guid.NewGuid():N}";

        var recorded = await Dispatcher.SendAsync(new RecordRestoreAttempt(Guid.CreateVersion7(), tenant, "export-9", 3, "ada"), new SystemPrincipal("restore-log"), Ct);

        Assert.True(recorded.IsSuccess, recorded.Error?.Message);
        Assert.Equal(1L, await Owner.RunAsync(pipeline, $"select count(*) from restore_attempts where \"Tenant\" = '{tenant}' and \"Lines\" = 3", Ct));
    }

    [Fact]
    public async Task A_digest_recorded_for_a_day_is_sent_for_that_day_alone()
    {
        var ada = NewMember();
        var day = new DateOnly(2026, 11, 30);

        var recorded = await Dispatcher.SendAsync(new RecordDigest(ada.Tenant, day, 3), ada, Ct);
        var sent = await Dispatcher.SendAsync(new DigestSent(ada.Tenant, day), ada, Ct);
        var other = await Dispatcher.SendAsync(new DigestSent(ada.Tenant, day.AddDays(1)), ada, Ct);

        Assert.True(recorded.IsSuccess, recorded.Error?.Message);
        Assert.Equal((true, false), (sent.Value, other.Value));
    }

    [Fact]
    public async Task The_nightly_start_starts_a_digest_per_tenant_the_app_lists()
    {
        // A day no other test names, already recorded for the one tenant the app lists, so the digest it starts stops at its guard
        // and takes no mail answer another test queued.
        var day = new DateOnly(2000, 1, 1).AddDays(Random.Shared.Next(100_000));
        Assert.True((await Dispatcher.SendAsync(new RecordDigest("acme", day, 0), new Member("ada", "acme"), Ct)).IsSuccess);

        var started = await Dispatcher.SendAsync(new StartNightlyDigests(day), new SystemPrincipal("nightly-digests"), Ct);

        Assert.Equal(1, started.Value);
    }

    [Fact]
    public async Task A_years_review_that_didnt_go_out_is_recorded_in_the_tenant()
    {
        var ada = NewMember();

        var recorded = await Dispatcher.SendAsync(new RecordReviewFailed(ada.Tenant, 2026, JobEnd.AttemptsSpent, "provider.unexpected_response", MayHaveReached: true), ada, Ct);
        var notes = await Dispatcher.SendAsync(new ListNotes(ada.Tenant), ada, Ct);

        Assert.True(recorded.IsSuccess, recorded.Error?.Message);
        Assert.Equal("The review of 2026 may have been mailed (AttemptsSpent, provider.unexpected_response).", Assert.Single(notes.Value).Text);
    }

    [Fact]
    public async Task A_years_review_is_mailed_under_its_key()
    {
        var ada = NewMember();
        var key = $"review:{ada.Tenant}:2026";
        Assert.True((await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "a year of it"), ada, Ct)).IsSuccess);
        pipeline.Mail.Answers(HttpStatusCode.Accepted);

        var reviewed = await Dispatcher.SendAsync(new ReviewYear(ada.Tenant, 2026), ada, Ct);

        Assert.True(reviewed.IsSuccess, reviewed.Error?.Message);
        // Waited out here, so the answer queued above is this review's and no later test's.
        await Owner.Until(() => Task.FromResult(pipeline.Mail.Sent.Any(s => s.SendId == key)), Ct);
        Assert.Contains("a year of it", pipeline.Mail.Sent.Single(s => s.SendId == key).Body, StringComparison.Ordinal);
    }
}
