using Levee.Oxbow;
using Oxbow;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// A member's job or process is held to their membership as it runs, so it runs only as a member: restored as anything else
/// (an app's restorer from before, the plain job principal) it's cancelled, never run unheld.
/// </summary>
public sealed class MemberJobTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Restores(Func<JobPrincipal, Principal> restore) : IJobPrincipals
    {
        public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) => ValueTask.FromResult(restore(job));
    }

    private static ServiceProvider With(Func<JobPrincipal, Principal>? restore)
    {
        var services = new ServiceCollection();
        if (restore is not null)
        {
            services.AddSingleton<IJobPrincipals>(new Restores(restore));
        }
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task A_members_work_restored_as_a_member_runs()
    {
        await using var services = With(job => new Person(job.Subject));

        var restored = await Run.RestoreAsync(services, "ada", system: false, scope: null, "enqueued", Ct, member: true);

        Assert.IsType<Person>(restored);
    }

    [Fact]
    public async Task A_members_work_restored_as_anything_else_is_cancelled()
    {
        await using var plain = With(restore: null);
        await using var legacy = With(job => new SystemPrincipal(job.Subject));

        var unrestored = await Assert.ThrowsAsync<JobCancelException>(() => Run.RestoreAsync(plain, "ada", system: false, scope: null, "enqueued", Ct, member: true));
        await Assert.ThrowsAsync<JobCancelException>(() => Run.RestoreAsync(legacy, "ada", system: false, scope: null, "started", Ct, member: true));

        Assert.StartsWith("A member (IMemberPrincipal) enqueued it, and the app's IJobPrincipals restored them as JobPrincipal", unrestored.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Work_queued_before_the_flag_restores_as_it_did()
    {
        await using var plain = With(restore: null);

        var restored = await Run.RestoreAsync(plain, "ada", system: false, scope: null, "enqueued", Ct);

        Assert.IsType<JobPrincipal>(restored);
    }

    [Fact]
    public async Task Work_a_limited_credential_queued_is_restored_held_to_its_access()
    {
        await using var plain = With(restore: null);

        var restored = await Run.RestoreAsync(plain, "key-1", system: false, scope: "acme:live", "enqueued", Ct, access: ["integration"]);

        Assert.Equal(["integration"], Assert.IsType<JobPrincipal>(restored).Access!);
        Assert.Equal(["integration"], CredentialLimits.Of(restored)!);
    }
}
