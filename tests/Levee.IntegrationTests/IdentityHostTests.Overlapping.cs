using System.Net;
using Levee.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// Callbacks of one browser's sign-in overlapping, a write a guest's handler sent outliving it, and a continuation reached from
/// another site: each holds the guarantee all the same.
/// </summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task A_try_refused_while_an_earlier_try_was_on_its_way_keeps_the_transfer_that_earlier_try_moves_for_its_member()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, MovesNotes);
        var faults = new ModelFaults();
        // Every request refreshes: the guest's session ends with the first one after its tokens are revoked.
        var (web, platform) = await FunnelWebAsync(host, faults, recheck: TimeSpan.FromMilliseconds(1));
        await using var _web = web;
        using var _platform = platform;
        using var browser = new ModelBrowser(host, web);
        var (ada, bea) = (Address(), Address());
        using (var signedUp = Client(host))
        {
            await CodeSignInAsync(signedUp, bea, client: "funnel");
        }
        Outbox.RefusingMembers[await AccountOfAsync(host, bea)] = true;
        var (key, noted) = await FirstFormAsync(browser);
        browser.Keep(ModelWeb, noted);
        var guest = (await noted.Content.ReadAsStringAsync(Ct)).Split(':')[1];

        // Ada's callback marks the browser's session and sends its merge, held before the provider has it.
        var (held, hold) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        (faults.HeldMerge, faults.HoldMerge) = (held, hold);
        var adas = SignInToCallbackAsync(browser, ada);
        await held.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // Bea's sign-in, from the epoch Ada's marked: refused by the app.
        var (_, byBea) = await SignInToCallbackAsync(browser, bea);
        browser.Keep(ModelWeb, byBea);
        hold.SetResult();
        var (_, byAda) = await adas;
        browser.Keep(ModelWeb, byAda);
        var after = await WhoAsync(browser);
        var (_, beaAgain) = await SignInToCallbackAsync(browser, bea);
        browser.Keep(ModelWeb, beaAgain);
        var (_, adaAgain) = await SignInToCallbackAsync(browser, ada);
        browser.Keep(ModelWeb, adaAgain);

        Assert.Equal(HttpStatusCode.BadRequest, byBea.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, byAda.StatusCode);
        Assert.DoesNotContain("Person", after, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, beaAgain.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, adaAgain.StatusCode);
        Assert.Equal($"Person:{await AccountOfAsync(host, ada)}", await WhoAsync(browser));
        Assert.Equal([key], Outbox.MovedNotes[guest]);
    }

    [Theory]
    [InlineData("identity.guest_note_unawaited")]
    [InlineData("identity.guest_note_sent_unawaited")]
    public async Task A_guests_write_its_handler_sent_and_didnt_wait_for_holds_the_move_off_until_it_commits(string operation)
    {
        var db = await DatabaseAsync();
        var gate = new Outbox.Gate();
        await using var host = await HostAsync(db, MovesNotes, services: s => s.AddScoped<IAdmission>(_ => new GatedNoteAdmission(gate)));
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now();
        var person = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var note = Guid.CreateVersion7();

        // Its handler sends the note (or a write that sends it) and returns; the note's own transaction is held as it's admitted.
        GatedNoteAdmission.Armed = guest;
        var sending = SendAsync(Client(host), operation, new { tenant = guest, note }, guestToken);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var merging = MergeAsync(Client(host), person, guestToken, guest, NewTransfer(), since);
        for (var tries = 0; tries < 300 && await WaitingLocksAsync(db) == 0; tries++)
        {
            await Task.Delay(50, Ct);
        }
        var waited = (await WaitingLocksAsync(db), merging.IsCompleted);
        gate.Released.SetResult();
        await Outbox.Unawaited[guest].WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(HttpStatusCode.OK, (await sending.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Status);
        Assert.Equal((1L, false), waited);
        Assert.Equal((HttpStatusCode.OK, "True"), await merging);
        Assert.Equal(new HashSet<Guid> { note }, await NotesInAsync(db, guest));
        Assert.Equal(new HashSet<Guid> { note }, Outbox.MovedNotes[guest]);
    }

    [Fact]
    public async Task A_steps_continuation_reached_from_another_site_is_the_step_taken_again_even_with_its_nonce()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, MovesNotes);
        var (web, platform) = await FunnelWebAsync(host);
        await using var _web = web;
        using var _platform = platform;
        using var browser = new ModelBrowser(host, web);
        var elsewhere = new Uri("https://elsewhere.test/");
        using var step = await browser.SendAsync(new Hop(HttpMethod.Get, new Uri(ModelWeb, LeveeSignIn.SignInPath + "?returnUrl=/whoami"), elsewhere, SameSite: false), Ct);
        browser.Keep(ModelWeb, step);
        var at = new Uri(ModelWeb, WebUtility.HtmlDecode(Refresh().Match(await step.Content.ReadAsStringAsync(Ct)).Groups[1].Value));

        // The same continuation, its step's cookie in the jar, reached by a link from another site.
        using var linked = await browser.SendAsync(new Hop(HttpMethod.Get, at, elsewhere, SameSite: false), Ct);

        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        Assert.Matches(Refresh(), await linked.Content.ReadAsStringAsync(Ct));
    }
}

/// <summary>A guest's write whose handler sends its note and returns without waiting for it.</summary>
[Operation("identity.guest_note_unawaited", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GuestNoteUnawaited(string Tenant, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A guest's write whose handler sends, without waiting, a write that itself sends the note and waits for it.</summary>
[Operation("identity.guest_note_sent_unawaited", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GuestNoteSentUnawaited(string Tenant, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class GuestNoteSentUnawaitedHandler(Dispatcher dispatcher) : IOperationHandler<GuestNoteSentUnawaited, Unit>
{
    public Task<Result<Unit>> HandleAsync(GuestNoteSentUnawaited operation, OperationContext context, CancellationToken ct)
    {
        Outbox.Unawaited[operation.Tenant] = dispatcher.SendAsync(new GuestNoteSent(operation.Tenant, operation.Note), context.Principal, CancellationToken.None);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class GuestNoteUnawaitedHandler(Dispatcher dispatcher) : IOperationHandler<GuestNoteUnawaited, Unit>
{
    public Task<Result<Unit>> HandleAsync(GuestNoteUnawaited operation, OperationContext context, CancellationToken ct)
    {
        Outbox.Unawaited[operation.Tenant] = dispatcher.SendAsync(new Sample.Contracts.CreateNote(operation.Note, operation.Tenant, "unawaited"), context.Principal,
            CancellationToken.None);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}
