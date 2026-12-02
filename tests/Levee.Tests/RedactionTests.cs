using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

[Operation("probe.register", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record Register(string Handle, [property: Personal] string Email) : IOperation<string>;

internal sealed class RegisterHandler : IOperationHandler<Register, string>
{
    public Task<Result<string>> HandleAsync(Register operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(operation.Email);
}

public sealed record Contact([property: Personal] string Email, string Kind);

[Operation("probe.sign_up", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SignUp(string Handle, Contact Contact, IReadOnlyList<Contact> Others,
    [property: Secret, System.Text.Json.Serialization.JsonPropertyName("pw")] string Password) : IOperation<Unit>;

internal sealed class SignUpHandler : IOperationHandler<SignUp, Unit>
{
    public Task<Result<Unit>> HandleAsync(SignUp operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

[System.Text.Json.Serialization.JsonDerivedType(typeof(EmailContact), "email")]
public abstract record ContactMethod;

public sealed record EmailContact([property: Personal] string Address) : ContactMethod;

[Operation("probe.reach", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReachOut(ContactMethod Contact) : IOperation<Unit>;

internal sealed class ReachOutHandler : IOperationHandler<ReachOut, Unit>
{
    public Task<Result<Unit>> HandleAsync(ReachOut operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

public sealed record Visitor([property: Personal] string Email);

[Operation("probe.visits", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record LogVisits(Dictionary<DateOnly, Visitor> ByDay, Dictionary<Tier, Visitor> ByTier, IReadOnlyDictionary<string, Visitor> ByName) : IOperation<Unit>;

public enum Tier { Gold }

internal sealed class LogVisitsHandler : IOperationHandler<LogVisits, Unit>
{
    public Task<Result<Unit>> HandleAsync(LogVisits operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

[System.Text.Json.Serialization.JsonDerivedType(typeof(Card), "card")]
public abstract record PaymentMethod;

public sealed record Card([property: Secret] string Token, string Last4) : PaymentMethod;

public interface IReachable
{
    [Personal] string Email { get; }
}

public sealed record Reachable(string Email) : IReachable;

[Operation("probe.pay", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddPayment(PaymentMethod Method, Reachable Owner) : IOperation<Unit>;

internal sealed class AddPaymentHandler : IOperationHandler<AddPayment, Unit>
{
    public Task<Result<Unit>> HandleAsync(AddPayment operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

public class ContactBase
{
    public string Email { get; init; } = "";
}

public sealed class ViaBase : ContactBase, IReachable;

public interface IHolder
{
    [Personal, System.Text.Json.Serialization.JsonPropertyName("holder_email")] string Email { get; }
}

public sealed record Holder(string Email, string Plan) : IHolder;

public interface IPayer
{
    string Card { get; }
}

public sealed record Payer([property: Secret] string Card) : IPayer;

public sealed record Account(IHolder Holder, IPayer Payer);

public readonly record struct ContactValue([property: Personal] string Email);

public sealed record MaybeContact(ContactValue? Primary);

[System.Text.Json.Serialization.JsonPolymorphic(UnknownDerivedTypeHandling = System.Text.Json.Serialization.JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[System.Text.Json.Serialization.JsonDerivedType(typeof(Known), "known")]
public interface IShape
{
    [System.Text.Json.Serialization.JsonPropertyName("shape_owner")] string Owner { get; }
}

public sealed record Known(string Owner) : IShape;

public sealed record Unlisted([property: Personal] string Owner) : IShape;

public sealed record Drawing(IShape Shape);

public sealed record Pay(IPayer Payer);

public interface INamed
{
    [Personal] string Email { get; }
}

public interface IReachableBy
{
    string Email { get; }
}

public sealed class Person : INamed, IReachableBy
{
    public string Email { get; init; } = "";
}

public sealed record ViaSibling(IReachableBy Who);

[System.Text.Json.Serialization.JsonConverter(typeof(EmailAddressConverter))]
[ValueObject(typeof(string))]
public sealed record EmailAddress([property: Secret] string Value);

public sealed class EmailAddressConverter : System.Text.Json.Serialization.JsonConverter<EmailAddress>
{
    public override EmailAddress Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        new(reader.GetString()!);

    public override void Write(System.Text.Json.Utf8JsonWriter writer, EmailAddress value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}

public sealed record Mailing(EmailAddress To, IReadOnlyList<EmailAddress> Cc);

public enum Level { Low, High }

public class Settings
{
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<Level>))]
    public Level Level { get; init; }

    public int Count { get; init; }

}

public sealed record Configured(Settings Settings);

public sealed record Credential([property: Secret] string Token);

[System.Text.Json.Serialization.JsonConverter(typeof(VaultConverter))]
[ValueObject(typeof(string))]
public sealed record Vault([property: Personal] Credential Owner);

public sealed class VaultConverter : System.Text.Json.Serialization.JsonConverter<Vault>
{
    public override Vault Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        new(new Credential(reader.GetString()!));

    public override void Write(System.Text.Json.Utf8JsonWriter writer, Vault value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Owner.Token);
}

[System.Text.Json.Serialization.JsonConverter(typeof(HolderConverter))]
[ValueObject(typeof(string))]
public sealed class FieldHolder
{
    [System.Text.Json.Serialization.JsonInclude] internal Credential? Kept = null;
}

public sealed class HolderConverter : System.Text.Json.Serialization.JsonConverter<FieldHolder>
{
    public override FieldHolder Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => new();

    public override void Write(System.Text.Json.Utf8JsonWriter writer, FieldHolder value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Kept?.Token);
}

public sealed record Counts(int[] Values, byte[] Raw);

public record Tallies
{
    public List<int> Values { get; init; } = [];

}

public record Shown
{
    public string Name { get; init; } = "visible";
}

public sealed record Hiding : Shown
{
    [Personal] public new string Name { get; init; } = "hidden";
}

public sealed record Shows(Shown Item);

[Operation("probe.tally", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record Tally(int[] Values, byte[] Raw) : IOperation<Unit>;

internal sealed class TallyHandler : IOperationHandler<Tally, Unit>
{
    public Task<Result<Unit>> HandleAsync(Tally operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

public interface ILabelled
{
    string Label { get; }
}

public sealed record Labelled([property: Personal] string Label, List<int> Counts) : ILabelled;

public sealed record Labels(ILabelled Item, List<int> Counts);

public sealed class RedactionTests
{
    private static readonly Member Admin = new("ada", "acme", Admin: true);

    [Fact]
    public async Task Personal_data_reaches_the_handler_but_not_the_audit_or_the_outcome()
    {
        var store = new Store();
        var outcomes = new Outcomes();
        var dispatcher = DispatcherTests.Services(store, outcomes).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new Register("ada", "ada@example.com"), new Member("ada", null, Admin: true), CancellationToken.None);

        Assert.Equal("ada@example.com", result.Value);
        Assert.Equal("""{"handle":"ada","email":"[personal]"}""", Assert.Single(store.Audited).Input);
        Assert.DoesNotContain("ada@example.com", Assert.Single(outcomes.Seen).Input, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Redaction_reaches_nested_records_lists_and_renamed_fields()
    {
        var store = new Store();
        var outcomes = new Outcomes();
        var dispatcher = DispatcherTests.Services(store, outcomes).GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new SignUp("ada", new Contact("ada@example.com", "work"), [new Contact("bo@example.com", "home")], "hunter2"), Admin, CancellationToken.None);

        var input = Assert.Single(store.Audited).Input;
        Assert.DoesNotContain("example.com", input, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", input, StringComparison.Ordinal);
        Assert.Contains("\"pw\":\"[secret]\"", input, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"work\"", input, StringComparison.Ordinal);
        Assert.Equal("contact.email", LeveeJson.FindSecret(typeof(Nested)));
    }

    public sealed record Nested(Inner Contact);

    public sealed record Inner([property: Secret] string Email);

    [Fact]
    public async Task A_derived_type_is_redacted_as_itself()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new ReachOut(new EmailContact("ada@example.com")), Admin, CancellationToken.None);

        Assert.DoesNotContain("example.com", Assert.Single(store.Audited).Input, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Personal_data_under_any_dictionary_key_is_redacted()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new LogVisits(
            new() { [new DateOnly(2026, 1, 1)] = new("ada@example.com") },
            new() { [Tier.Gold] = new("bob@example.com") },
            new Dictionary<string, Visitor> { ["Cy"] = new("cy@example.com") }), Admin, CancellationToken.None);

        var audited = Assert.Single(store.Audited).Input;
        Assert.DoesNotContain("example.com", audited, StringComparison.Ordinal);
        Assert.Contains("2026-01-01", audited, StringComparison.Ordinal);
    }

    [Fact]
    public void An_expando_is_redacted_by_each_value_it_holds()
    {
        System.Dynamic.ExpandoObject bag = new();
        ((IDictionary<string, object?>)bag)["who"] = new Visitor("bob@example.com");

        Assert.DoesNotContain("example.com", LeveeJson.Redact(bag, typeof(System.Dynamic.ExpandoObject)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_mark_on_an_abstract_or_interface_member_holds_for_its_implementation()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new AddPayment(new Card("tok_live_SECRET", "4242"), new Reachable("ada@example.com")), Admin, CancellationToken.None);

        var audited = Assert.Single(store.Audited).Input;
        Assert.DoesNotContain("tok_live_SECRET", audited, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", audited, StringComparison.Ordinal);
        Assert.Contains("4242", audited, StringComparison.Ordinal);
        Assert.Equal(true, LeveeJson.Schema(typeof(Card))["properties"]!["token"]!["writeOnly"]?.GetValue<bool>());
    }

    [Fact]
    public void A_mark_on_an_interface_holds_for_a_base_class_property_that_implements_it()
    {
        Assert.DoesNotContain("example.com", LeveeJson.Redact(new ViaBase { Email = "ada@example.com" }, typeof(ViaBase)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_member_written_through_an_interface_is_redacted_by_the_interfaces_wire_name_and_either_mark()
    {
        var audited = LeveeJson.Redact(new Account(new Holder("ada@example.com", "gold"), new Payer("4242424242424242")), typeof(Account));

        Assert.DoesNotContain("example.com", audited, StringComparison.Ordinal);
        Assert.DoesNotContain("4242", audited, StringComparison.Ordinal);
        Assert.Contains("\"holder_email\":\"[personal]\"", audited, StringComparison.Ordinal);
    }

    [Fact]
    public void A_marked_member_inside_a_nullable_value_is_redacted()
    {
        Assert.DoesNotContain("example.com", LeveeJson.Redact(new MaybeContact(new ContactValue("ada@example.com")), typeof(MaybeContact)), StringComparison.Ordinal);
        Assert.Contains("\"primary\":null", LeveeJson.Redact(new MaybeContact(null), typeof(MaybeContact)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_the_serializer_falls_back_from_is_redacted_by_what_it_writes()
    {
        var audited = LeveeJson.Redact(new Drawing(new Unlisted("ada@example.com")), typeof(Drawing));

        Assert.DoesNotContain("example.com", audited, StringComparison.Ordinal);
        Assert.Contains("\"shape_owner\":\"[personal]\"", audited, StringComparison.Ordinal);
    }

    [Fact]
    public void A_secret_only_an_implementation_marks_is_found_in_the_value()
    {
        Assert.Null(LeveeJson.FindSecret(typeof(Pay)));
        Assert.Equal("card", LeveeJson.FindSecretIn(new Pay(new Payer("4242")), typeof(Pay)));
    }

    [Fact]
    public void A_mark_on_a_sibling_interface_holds_through_the_other()
    {
        Assert.DoesNotContain("example.com", LeveeJson.Redact(new ViaSibling(new Person { Email = "ada@example.com" }), typeof(ViaSibling)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_its_own_converter_writes_whole_is_marked_whole()
    {
        var mailing = new Mailing(new EmailAddress("ada@example.com"), [new EmailAddress("bob@example.com")]);

        var audited = LeveeJson.Redact(mailing, typeof(Mailing));

        Assert.DoesNotContain("example.com", audited, StringComparison.Ordinal);
        Assert.Equal("EmailAddress", LeveeJson.FindSecret(typeof(EmailAddress)));
        Assert.NotNull(LeveeJson.FindSecretIn(mailing, typeof(Mailing)));
    }

    [Fact]
    public void Redaction_writes_what_the_serializer_would_wherever_nothing_is_marked()
    {
        var settings = new Configured(new Settings
        {
            Level = Level.High,
            Count = 7,
        });

        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(settings, LeveeJson.Options), LeveeJson.Redact(settings, typeof(Configured)));
    }

    [Fact]
    public void A_secret_below_a_personal_member_of_an_opaque_value_is_a_secret()
    {
        Assert.Equal("Vault", LeveeJson.FindSecret(typeof(Vault)));
        Assert.DoesNotContain("tok", LeveeJson.Redact(new Vault(new Credential("tok_live")), typeof(Vault)), StringComparison.Ordinal);
        Assert.Equal("FieldHolder", LeveeJson.FindSecret(typeof(FieldHolder)));
    }

    [Fact]
    public void Arrays_redact_as_their_elements()
    {
        var counts = new Counts([1, 2], [3]);

        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(counts, LeveeJson.Options), LeveeJson.Redact(counts, typeof(Counts)));
    }

    [Fact]
    public void Unmarked_members_redact_as_the_serializer_writes_them()
    {
        var tallies = new Tallies { Values = [1, 2] };
        var shows = new Shows(new Hiding());

        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(tallies, LeveeJson.Options), LeveeJson.Redact(tallies, typeof(Tallies)));
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(shows, LeveeJson.Options), LeveeJson.Redact(shows, typeof(Shows)));
    }

    [Fact]
    public async Task A_write_with_arrays_commits_with_its_audit()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new Tally([1, 2], [3]), new Member("ada", "acme", Admin: true), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Contains("[1,2]", Assert.Single(store.Audited).Input, StringComparison.Ordinal);
    }

    [Fact]
    public void Numbers_are_numbers_on_the_wire_and_marks_hold_through_an_interface()
    {
        var audited = LeveeJson.Redact(new Labels(new Labelled("Example label", [1]), [7]), typeof(Labels));

        Assert.DoesNotContain("Example label", audited, StringComparison.Ordinal);
        Assert.Contains("\"counts\":[7]", audited, StringComparison.Ordinal);
    }
}
