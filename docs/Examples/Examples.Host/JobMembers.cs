using Levee;

namespace Examples.Host;

/// <summary>
/// A member's job, or a process a member started, runs as that member in the tenant it was enqueued in, so the access policy
/// holds each run as it held the member; the platform's own runs as itself.
/// </summary>
internal sealed class JobMembers : IJobPrincipals
{
    public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) =>
        ValueTask.FromResult<Principal>(job is { System: false, Scope: { Length: > 0 } tenant } ? new Member(job.Subject, tenant) : job);
}
