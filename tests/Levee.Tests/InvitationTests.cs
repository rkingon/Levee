namespace Levee.Tests;

/// <summary>An invitation's address, as it's matched against a verified one, and its delivery, as the Host's start holds it.</summary>
public sealed class InvitationTests
{
    [Theory]
    [InlineData(" Ada@Example.test ", "ADA@EXAMPLE.TEST")]
    [InlineData("+1 (555) 010-0199", "+15550100199")]
    [InlineData("+1.555.010.0199", "+15550100199")]
    [InlineData("a@", null)]
    [InlineData("ada @example.test", null)]
    [InlineData("Ada <ada@example.test>", null)]
    [InlineData("5550100199", null)]
    [InlineData("+12", null)]
    [InlineData("", null)]
    public void An_address_is_an_email_or_a_phone_number_in_one_form(string address, string? canonical) =>
        Assert.Equal(canonical, Levee.Addresses.Canonical(address));

    [Fact]
    public void An_email_past_its_length_is_none()
    {
        var local = new string('a', 64);
        Assert.Null(Levee.Addresses.Canonical($"{local}@{new string('b', 190)}.test"));
    }

    [Fact]
    public void A_delivery_carries_its_address_to_the_handler_and_keeps_it_out_of_the_audit()
    {
        static string? Why<T>(Func<InvitationDelivery, T> send) where T : IOperation<Unit> =>
            InvitationDeliveryAtStart.Unmarked(new MembershipRoles().Invitations(send).Delivery!);

        Assert.Null(Why(i => new DeliveredOp(i.Address, i.Partition)));
        Assert.Equal("keeps the address in a member the audit records whole", Why(i => new UnmarkedOp(i.Address, i.Partition)));
        Assert.Equal("is made without the invitation's address, so it would be sent to no one", Why(i => new AddresslessOp(i.Partition)));
    }
}

[Operation("probe.invitation_delivered", "system", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record DeliveredOp([property: Personal] string To, string Tenant) : IOperation<Unit>;

[Operation("probe.invitation_unmarked", "system", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record UnmarkedOp(string To, string Tenant) : IOperation<Unit>;

[Operation("probe.invitation_addressless", "system", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record AddresslessOp(string Tenant) : IOperation<Unit>;

internal sealed class DeliveredOpHandler : IOperationHandler<DeliveredOp, Unit>
{
    public Task<Result<Unit>> HandleAsync(DeliveredOp operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class UnmarkedOpHandler : IOperationHandler<UnmarkedOp, Unit>
{
    public Task<Result<Unit>> HandleAsync(UnmarkedOp operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class AddresslessOpHandler : IOperationHandler<AddresslessOp, Unit>
{
    public Task<Result<Unit>> HandleAsync(AddresslessOp operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}
