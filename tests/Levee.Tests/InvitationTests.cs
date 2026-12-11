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

    [Theory]
    [InlineData(" Ada@Example.test ", AddressKind.Email, "ada@example.test")]
    [InlineData("+12345678@example.test", AddressKind.Email, "+12345678@example.test")]
    [InlineData("+1 (555) 010-0199", AddressKind.Phone, "+15550100199")]
    [InlineData("+call15550100199", null, null)]
    [InlineData("(-+15550100199)", null, null)]
    [InlineData("+1555+0100199", null, null)]
    [InlineData("15550100199", null, null)]
    [InlineData("ada@", null, null)]
    public void An_address_is_typed_once_by_its_form_and_kept_as_sign_in_keeps_it(string typed, AddressKind? kind, string? kept) =>
        Assert.Equal(kind is { } k ? (k, kept!) : null, Levee.Addresses.SignIn(typed));

    [Fact]
    public void A_providers_answers_are_each_address_once_confirmed_over_vouched()
    {
        var typed = Levee.Addresses.Typed([
            new("Ada@Example.test", AddressVerification.Vouched), new("+1 555 010 0199", AddressVerification.Confirmed),
            new("ada@example.test", AddressVerification.Confirmed), new("+15550100199", AddressVerification.Vouched), new("not one", AddressVerification.Confirmed),
        ]);

        Assert.Equal([new("ada@example.test", AddressVerification.Confirmed), new VerifiedAddress("+15550100199", AddressVerification.Confirmed)], typed);
    }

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
