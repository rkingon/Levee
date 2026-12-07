using Levee;
using Sample.Application;

namespace Sample.Adapters;

/// <summary>Told in the app's own inbox: nothing outside to reach.</summary>
[Adapter("inbox")]
internal sealed class InboxChannel : INoteChannel
{
    public Task<Result<Unit>> TellAsync(string follower, string text, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
}

/// <summary>Told by a pager's vendor, where the deployment offers it.</summary>
[Adapter("pager")]
internal sealed class PagerChannel(PagerSettings settings) : INoteChannel
{
    public Task<Result<Unit>> TellAsync(string follower, string text, CancellationToken ct) =>
        Task.FromResult(settings.Url.IsAbsoluteUri ? Result<Unit>.Success(Unit.Value) : Error.Unavailable("pager.unset", "The pager has no address."));
}

/// <summary>The pager's address and key, needed only where <c>Sample:Channels</c> offers <c>pager</c>.</summary>
[Settings("Pager", Adapter = typeof(PagerChannel))]
internal sealed partial record PagerSettings(Uri Url, [property: Secret] string Key);
