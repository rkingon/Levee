using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>A web guest's merge whose answer was lost recovers for the member it moved the work to, and for no one else.</summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task A_merge_committed_for_one_person_answers_its_retry_by_another_as_moved_and_the_first_recovers_it_after_the_guest_is_forgotten()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now();
        var ada = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var bea = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var transfer = NewTransfer();

        // Ada's merge commits; its answer is lost, and the web's try proves Bea.
        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(api, ada, guestToken, guest, transfer, since));
        var byBea = await MergeAsync(api, bea, guestToken, guest, transfer, since);
        var byBeaElsewhere = await MergeAsync(api, bea, null, guest, NewTransfer(), since);
        var byAda = await MergeAsync(api, ada, null, guest, transfer, since);
        await OwnerScalarAsync(db, $"delete from identity.levee_guests where subject = '{guest}'");
        var forgotten = await MergeAsync(api, ada, null, guest, transfer, since);

        Assert.Equal((HttpStatusCode.Conflict, "guest_moved"), byBea);
        // Whatever transfer the web's try carries: the work is Ada's to recover.
        Assert.Equal((HttpStatusCode.Conflict, "guest_moved"), byBeaElsewhere);
        Assert.Equal((HttpStatusCode.OK, "True"), byAda);
        Assert.Equal((HttpStatusCode.OK, "True"), forgotten);
        var member = await SubjectAsync(host, ada);
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{member}"]);
        Assert.Equal([$"{guest}->{member}"], Outbox.Promotions.Keys.Where(k => k.StartsWith(guest + "->", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_settled_moves_outcome_is_kept_a_day_from_when_it_settled_however_short_a_guests_life()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await HostAsync(db, m =>
        {
            Guests(m);
            m.GuestLifetime = TimeSpan.FromMinutes(1);
        }, services: s => s.AddSingleton<TimeProvider>(clock));
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now(clock);
        var address = Address();
        var person = Access(await CodeSignInAsync(Client(host), address, client: "funnel"));
        var transfer = NewTransfer();
        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(api, person, guestToken, guest, transfer, since));

        // Past the guest's life and the guest's own record, within the web's hour of trying its sign-in again.
        clock.Advance(TimeSpan.FromMinutes(59));
        await OwnerScalarAsync(db, $"delete from identity.levee_guests where subject = '{guest}'");
        await using (var connection = await host.Services.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login).OpenConnectionAsync(Ct))
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<GuestMoveStore>().SweepAsync(connection, TimeSpan.FromMinutes(1), Ct);
        }

        // The web's try then: a sign-in of its own, the same person.
        var again = Now(clock);
        var recovering = Access(await CodeSignInAsync(Client(host), address, client: "funnel"));

        Assert.Equal((HttpStatusCode.OK, "True"), await MergeAsync(api, recovering, null, guest, transfer, again));
    }
}
