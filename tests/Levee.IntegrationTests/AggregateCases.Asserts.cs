namespace Levee.Cases;

internal static partial class AggregateCases
{
    /// <summary>What the store answered is the case's answer, and as transient as the page says.</summary>
    public static void Answered<T>(string id, Result<T> result)
    {
        var expected = Of(id).Answer;
        if (expected == Answer.Succeeds)
        {
            Assert.True(result.IsSuccess, result.Error?.Message);
            return;
        }
        Assert.False(result.IsSuccess, $"{id} succeeded, where it's answered {expected}.");
        var error = result.Error!;
        Assert.Equal(expected switch
        {
            Answer.Stale => (ErrorKind.Conflict, LeveeErrors.Stale),
            Answer.Contention => (ErrorKind.Unavailable, LeveeErrors.Contention),
            _ => (ErrorKind.Internal, LeveeErrors.Internal),
        }, (error.Kind, error.Code));
        Assert.Equal(Transient(expected), error.Transient);
    }

    /// <summary>A fresh call of the case's operation, once the first was answered: what the page says a retry does.</summary>
    public static void Retried<T>(string id, Result<T> again)
    {
        switch (Of(id).Retry)
        {
            case Retry.FreshCallSucceeds or Retry.Automatic:
                Assert.True(again.IsSuccess, $"{again.Error?.Code}: {again.Error?.Message}");
                break;
            case Retry.SameAnswer:
                Answered(id, again);
                break;
            default:
                Assert.Fail($"{id} has nothing to retry.");
                break;
        }
    }
}
