using Levee;

namespace Sample.Application;

/// <summary>
/// Where a note's followers may be told of it: each tenant picks among those its deployment offers, so the set is
/// configuration, and a deployment that has no pager's account offers no pager.
/// </summary>
[Port(Many = true, OfferedBy = "Sample:Channels")]
public interface INoteChannel
{
    Task<Result<Unit>> TellAsync(string follower, string text, CancellationToken ct);
}
