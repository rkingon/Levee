using Examples.Composition;
using Examples.Contracts;
using Levee;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests;

/// <summary>A person's own verified addresses, and who holds one, asked by the platform's staff alone.</summary>
[Collection(PipelineFixture.Name)]
public sealed class AddressesTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    [Fact]
    public async Task A_person_reads_their_own_phone_and_staff_find_who_holds_it()
    {
        var phone = $"+1555{Random.Shared.Next(1_000_000, 9_999_999)}";
        var staff = new Staff($"ops-{Guid.NewGuid():N}", "session");
        await using (var owner = new NpgsqlConnection(pipeline.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var seed = new NpgsqlCommand($"""
                begin;
                select set_config('levee.platform', 'on', true);
                insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{staff.Subject}', now());
                commit;
                """, owner);
            await seed.ExecuteNonQueryAsync(Ct);
        }
        var email = $"ivy-{Guid.NewGuid():N}@example.test";
        using (var scope = pipeline.Host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = new IdentityUser { Email = email, PhoneNumber = phone, PhoneNumberConfirmed = true };
            user.UserName = user.Id;
            Assert.True((await users.CreateAsync(user)).Succeeded);
            var ivy = new Person(user.Id);

            var contact = await Dispatcher.SendAsync(new ProfileContact(), ivy, Ct);
            var held = await Dispatcher.SendAsync(new AddressHolder(phone), staff, Ct);
            var unconfirmed = await Dispatcher.SendAsync(new AddressHolder(email), staff, Ct);
            var byPerson = await Dispatcher.SendAsync(new AddressHolder(phone), ivy, Ct);

            Assert.Equal(new ProfileContactView(phone, null, false), contact.Value);
            Assert.Equal(user.Id, held.Value.Subject);
            Assert.Null(unconfirmed.Value.Subject);
            Assert.False(byPerson.IsSuccess);
        }
    }
}
