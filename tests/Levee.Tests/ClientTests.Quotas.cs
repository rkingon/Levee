using System.Net;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

public sealed partial class ClientTests
{
    [Fact]
    public async Task A_quota_spent_until_past_the_retry_window_is_answered_at_once_with_its_wait()
    {
        var tag = $"q{Guid.NewGuid():N}";

        // A clock that never moves: a wait for the quota would never end.
        var answered = await Client(time: new FakeTimeProvider()).SendAsync(new SpentQuota(tag, TimeSpan.FromHours(1)), Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal((LeveeErrors.QuotaExceeded, TimeSpan.FromHours(1)), (answered.Error!.Code, answered.Error.RetryAfter));
        Assert.Equal(1, SpentQuotaHandler.Calls(tag));
    }

    /// <summary>The caller's own rate, not the platform down: 429 with its wait, read back as its code.</summary>
    [Fact]
    public async Task A_quota_spent_is_answered_429_with_its_wait_and_read_back_as_its_code()
    {
        var tag = $"q{Guid.NewGuid():N}";
        HttpResponseMessage? seen = null;
        var watched = new Rewrite(answer => seen = answer);

        var answered = await Client(retries: 0, between: watched).SendAsync(new SpentQuota(tag, TimeSpan.FromMinutes(2)), Ct);

        Assert.Equal((HttpStatusCode.TooManyRequests, TimeSpan.FromMinutes(2)), (seen!.StatusCode, seen.Headers.RetryAfter?.Delta));
        Assert.Equal((LeveeErrors.QuotaExceeded, ErrorKind.Unavailable, true), (answered.Error!.Code, answered.Error.Kind, answered.Error.Transient));
    }

    [Fact]
    public async Task A_quota_spent_until_within_the_retry_window_is_tried_again_once_it_ends()
    {
        var tag = $"q{Guid.NewGuid():N}";

        var answered = await Client().SendAsync(new SpentQuota(tag, TimeSpan.FromMilliseconds(200)), Ct);

        Assert.True(answered.IsSuccess);
        Assert.Equal(2, SpentQuotaHandler.Calls(tag));
    }
}

/// <summary>A read refused quota.exceeded on its first call, with the wait it names, and answered after.</summary>
[Operation("probe.spent_quota", "member", Platform = true)]
public sealed record SpentQuota(string Tag, TimeSpan Wait) : IOperation<Unit>;

internal sealed class SpentQuotaHandler : IOperationHandler<SpentQuota, Unit>
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Sent = new(StringComparer.Ordinal);

    public static int Calls(string tag) => Sent.GetValueOrDefault(tag);

    public Task<Result<Unit>> HandleAsync(SpentQuota operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Sent.AddOrUpdate(operation.Tag, 1, (_, n) => n + 1) == 1
            ? Error.Unavailable(LeveeErrors.QuotaExceeded, "Spent for this window.", operation.Wait)
            : Result<Unit>.Success(Unit.Value));
}
