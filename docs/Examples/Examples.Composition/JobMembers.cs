using Levee;

namespace Examples.Composition;

// begin-snippet: job-principals
// A member's job, or a process a member started, runs as that member as they are now, held to their membership; the
// platform's own runs as itself.
internal sealed class JobMembers : IJobPrincipals
{
    public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) =>
        ValueTask.FromResult<Principal>(job switch
        {
            { Member: true } => new Person(job.Subject), // held to their memberships as they are now
            { System: false, Scope: { Length: > 0 } tenant } => new Member(job.Subject, tenant),
            _ => job,
        });
}
// end-snippet
