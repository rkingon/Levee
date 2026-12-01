using Levee;

namespace Examples.Application;

/// <summary>A tenant's accounts at a ledger it connected, by the connection the app keeps for it.</summary>
[Port]
public interface ILedgers
{
    Task<Result<Unit>> ConnectAsync(string connection, string code, Uri redirectUri, string codeVerifier, CancellationToken ct);

    Task<Result<decimal>> BalanceAsync(string connection, string account, CancellationToken ct);
}
