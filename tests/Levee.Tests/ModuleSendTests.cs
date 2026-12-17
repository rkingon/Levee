using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// A module's sender (an invitation's, a webhook's) runs the operations its module declared it runs and nothing else, whatever
/// word they share or the app's policy grants by kind; granted those as a module grants, the policy still decides them. Only the
/// platform acting as the module is its sender: a principal that merely shares its subject is judged as any.
/// </summary>
public sealed class ModuleSendTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Sender = "levee.invitations";

    private static (Dispatcher Dispatcher, List<bool> Granted) Build()
    {
        var granted = new List<bool>();
        var services = DispatcherTests.Services(new Store(), new Outcomes(), more: s =>
            s.AddSingleton<IAccessPolicy>(new Recording(granted)));
        var options = services.GetRequiredService<LeveeOptions>();
        options.ModuleSenders.Add(Sender);
        options.ModuleSends.Add(new ModuleSend(Sender, typeof(Echo)));
        return (services.GetRequiredService<Dispatcher>(), granted);
    }

    [Fact]
    public async Task The_sender_runs_its_declared_operation_granted_by_the_module_and_nothing_sharing_its_word()
    {
        var (dispatcher, granted) = Build();

        var declared = await dispatcher.SendAsync(new Echo("hi"), new SystemPrincipal(Sender), Ct);
        var queued = await dispatcher.SendAsync(new Echo("hi"), new JobPrincipal(Sender, System: true), Ct);
        var other = await dispatcher.SendAsync(new Sneak(), new SystemPrincipal(Sender), Ct);

        Assert.True(declared.IsSuccess, declared.Error?.Message);
        Assert.True(queued.IsSuccess, queued.Error?.Message);
        Assert.Equal([true, true], granted);
        Assert.Equal(LeveeErrors.AccessNotGranted, other.Error?.Code);
    }

    [Fact]
    public async Task A_principal_sharing_the_senders_subject_isnt_it()
    {
        var (dispatcher, granted) = Build();

        var person = await dispatcher.SendAsync(new Echo("hi"), new Member(Sender, "acme", Admin: true), Ct);

        Assert.True(person.IsSuccess, person.Error?.Message);
        Assert.Equal([false], granted);
    }

    [Fact]
    public async Task A_sender_whose_module_declares_nothing_now_runs_nothing()
    {
        var granted = new List<bool>();
        var services = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s.AddSingleton<IAccessPolicy>(new Recording(granted)));
        // Its delivery taken out of the app's options: a job it queued before still comes as it.
        services.GetRequiredService<LeveeOptions>().ModuleSenders.Add(Sender);

        var queued = await services.GetRequiredService<Dispatcher>().SendAsync(new Echo("hi"), new JobPrincipal(Sender, System: true), Ct);

        Assert.Equal(LeveeErrors.AccessNotGranted, queued.Error?.Code);
        Assert.Empty(granted);
    }

    // The app's policy, as permissive as one granting by kind: it records whether the module granted, and decides as before.
    private sealed class Recording(List<bool> granted) : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
        {
            granted.Add(request.ModuleGranted);
            return ValueTask.FromResult<Error?>(null);
        }
    }
}
