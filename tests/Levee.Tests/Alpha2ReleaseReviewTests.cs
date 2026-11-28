using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee.Tests;

public sealed class Alpha2ReleaseReviewTests
{
    public sealed record LegacyInvoice([property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] int Number);

    [Fact]
    public void Accepted_member_number_handling_round_trips_its_own_output()
    {
        // Refused where the catalog is made: a JSON attribute on a member is outside the contract language.
        Assert.Contains("JSON attribute", Assert.Throws<InvalidOperationException>(() => OperationCatalog.Prove([("review.invoice", typeof(LegacyInvoice))])).Message, StringComparison.Ordinal);
    }

    public sealed record Parcel(Alpha2ThirdReviewTests.Size Size);

    [Fact]
    public void An_enum_behind_a_value_object_is_outside_the_language()
    {
        // The catalog shows an enum by its names; through a value object it would show them unchecked (an alias, a flag).
        var refused = Assert.Throws<InvalidOperationException>(() => OperationCatalog.Prove([("review.parcel", typeof(Parcel))])).Message;

        Assert.Contains("is a value object written as the enum ParcelSize", refused, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => JsonSerializer.SerializeToElement(new Alpha2ThirdReviewTests.Size(Alpha2ThirdReviewTests.ParcelSize.Small), LeveeJson.Options));
    }
}
