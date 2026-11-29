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

    /// <summary>The next billing period, named by the month it starts, so deciding it again from the same state names the same one.</summary>
    public BillingPeriod Renew()
    {
        var period = new BillingPeriod(PaidThrough.ToString("yyyy-MM", CultureInfo.InvariantCulture), Monthly);
        PaidThrough = PaidThrough.AddMonths(1);
        return period;
    }
}

public sealed record BillingPeriod(string Id, decimal Amount);
