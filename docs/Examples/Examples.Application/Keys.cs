using System.Security.Cryptography;
using Examples.Contracts;
using Levee;

namespace Examples.Application;

internal sealed class IssueKeyHandler : IOperationHandler<IssueKey, IssuedKey>
{
    public Task<Result<IssuedKey>> HandleAsync(IssueKey operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<IssuedKey>>(new IssuedKey(operation.Id, RandomNumberGenerator.GetHexString(40, lowercase: true)));
}
