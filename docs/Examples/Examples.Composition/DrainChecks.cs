using Amazon.S3;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Composition;

// begin-snippet: start-check
// The S3 drain's client is the Composition's to register: a Host composed without it would start, look healthy, and fail at
// its first drain.
internal sealed class S3DrainAtStart(IServiceProviderIsService composed) : IStartCheck
{
    public Task<IReadOnlyList<StartProblem>> ProblemsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<StartProblem>>(composed.IsService(typeof(IAmazonS3)) ? [] :
        [
            new StartProblem("The workflows drain sends to S3 (Events:S3:Bucket is set), and no IAmazonS3 is composed, so its first drain would fail.",
                "services.AddEventStorage(configuration) in the Composition, beside its drains."),
        ]);
}
// end-snippet
