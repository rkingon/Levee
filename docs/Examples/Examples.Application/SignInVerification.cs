using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: vendor-code-port
/// <summary>A vendor that makes, sends and checks a one-time code.</summary>
[Port]
public interface ICodeVerifier
{
    /// <summary>Has a code sent, answering the vendor's reference to it.</summary>
    Task<Result<string>> SendAsync(string phone, [SendId] string key, CancellationToken ct);

    Task<Result<SignInCodeVerdict>> CheckAsync(string reference, string code, [SendId] string key, CancellationToken ct);
}

internal sealed class SendSignInVerificationHandler(ICodeVerifier verifier) : IOperationHandler<SendSignInVerification, string>
{
    public Task<Result<string>> HandleAsync(SendSignInVerification operation, OperationContext context, CancellationToken ct) =>
        verifier.SendAsync(operation.To, operation.Id.ToString(), ct);
}

internal sealed class CheckSignInVerificationHandler(ICodeVerifier verifier) : IOperationHandler<CheckSignInVerification, SignInCodeVerdict>
{
    public Task<Result<SignInCodeVerdict>> HandleAsync(CheckSignInVerification operation, OperationContext context, CancellationToken ct) =>
        verifier.CheckAsync(operation.Reference, operation.Code, operation.Id.ToString(), ct);
}
// end-snippet
