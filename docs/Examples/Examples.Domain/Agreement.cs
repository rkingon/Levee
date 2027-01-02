using Levee;

namespace Examples.Domain;

/// <summary>What a person agreed to as their account opened: kept after the account ends, with the phone they had as it closed.</summary>
public sealed class Agreement : IAggregateRoot
{
    private Agreement(string account, DateTimeOffset agreedAt)
    {
        Account = account;
        AgreedAt = agreedAt;
    }

    public string Account { get; private set; }

    public DateTimeOffset AgreedAt { get; private set; }

    [Personal]
    public string? Phone { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public static Agreement Accept(string account, DateTimeOffset now) => new(account, now);

    public void Close(string? phone, DateTimeOffset now) => (Phone, ClosedAt) = (phone, now);
}
