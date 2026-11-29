using System.Globalization;
using Levee;

namespace Examples.Domain;

public sealed class Subscription : IAggregateRoot
{
    private Subscription(Guid id, string tenant, decimal monthly, DateOnly paidThrough)
    {
        Id = id;
        Tenant = tenant;
        Monthly = monthly;
        PaidThrough = paidThrough;
    }

    public Guid Id { get; private set; }
    public string Tenant { get; private set; }
    public decimal Monthly { get; private set; }
    public DateOnly PaidThrough { get; private set; }

    public static Subscription Start(Guid id, string tenant, decimal monthly, DateOnly from) => new(id, tenant, monthly, from);

    /// <summary>The billing period to pay next, named by the month it starts.</summary>
    public string NextPeriod => PaidThrough.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>Whether <paramref name="period"/> is paid: renewing it again changes nothing and charges nothing.</summary>
    public bool Paid(string period) => string.CompareOrdinal(period, NextPeriod) < 0;

    public BillingPeriod Renew()
    {
        var period = new BillingPeriod(NextPeriod, Monthly);
        PaidThrough = PaidThrough.AddMonths(1);
        return period;
    }
}

public sealed record BillingPeriod(string Id, decimal Amount);
