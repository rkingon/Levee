namespace Levee;

/// <summary>
/// What a vendor's body may be, by one predicate compiled into LEVEE023 and into the provider client's check before a send,
/// so what the build allows and what's sent can't drift apart: a record class of the vendor's that the wire writes as an
/// object, or <c>Levee.Unit</c> for nothing. A record's members are its constructor's, required as declared, so the strict
/// wire holds the vendor to them and the record is the vendor's schema; a value read whole (text, a <c>JsonElement</c>, a
/// collection, a record that's one) holds the vendor to nothing, and a class's settable members to nothing it doesn't mark.
/// Each side states the same facts of the type, from its symbols or its metadata, and this decides.
/// </summary>
internal static class VendorBodies
{
    public const string Unit = "Levee.Unit";

    /// <summary>Why, and the conventional shape: what LEVEE023 and the check before a send both say after naming the body.</summary>
    public const string Refusal =
        "a vendor's body is one of its records, written as an object whose members the provider's strict wire holds the vendor to (required, and null only where declared), "
        + "and this holds it to nothing of its own. Fix: declare the body as a record class of the vendor's, its members as the vendor names them "
        + "(internal sealed record <YourVendorBody>(<YourMembers>)), and send or read that; a body with nothing to read is Unit";

    /// <summary>
    /// Whether a body of the type <paramref name="name"/> (its full name) is one: <see cref="Unit"/>, or a record class
    /// (<paramref name="recordClass"/>) whose root the wire writes as an object.
    /// </summary>
    public static bool Admits(string name, bool recordClass, VendorBodyRoot root) => name == Unit || (recordClass && root == VendorBodyRoot.Object);

    /// <summary>
    /// What System.Text.Json writes a type as at its root, by the order it picks a converter in: a converter the type itself
    /// names (<c>[JsonConverter]</c>, <paramref name="converted"/>) writes whatever it writes; a type that's enumerable
    /// (<c>System.Collections.IEnumerable</c>, <paramref name="enumerable"/>) is an array, or an object of keys; anything
    /// else is an object of its members.
    /// </summary>
    public static VendorBodyRoot Root(bool converted, bool enumerable) =>
        converted ? VendorBodyRoot.Converted : enumerable ? VendorBodyRoot.Collection : VendorBodyRoot.Object;

    /// <summary>Why a form's member isn't one, and the conventional shape: what LEVEE023 and the check before a send both say after naming it.</summary>
    public const string FormRefusal =
        "a form-encoded body (application/x-www-form-urlencoded) is a record of the vendor's whose every member the provider's wire writes as one value, a field of the form, "
        + "and a list, an object or a value a converter writes has no field to be. Fix: declare each member as text, a number, a boolean, an enum, a Guid or a date, "
        + "named as the vendor names the field (internal sealed record <YourVendorForm>(string <YourField>)); a vendor that takes a nested body takes it as JSON, "
        + "ProviderRequest.Post(\"<your-path>\", <yourBody>)";

    /// <summary>
    /// What a form's member may be: a type the wire writes as one JSON value, by its full name with <c>Nullable</c> taken
    /// off (a null member is left out of the form), or an enum, which the wire writes by name; neither when a converter
    /// (<paramref name="converted"/>, the member's or its type's) writes it, which may write anything.
    /// </summary>
    public static bool FormValue(string name, bool isEnum, bool converted) => !converted && (isEnum || FormValues.Contains(name));

    private static readonly HashSet<string> FormValues = new(StringComparer.Ordinal)
    {
        "System.String", "System.Char", "System.Boolean", "System.Byte", "System.SByte", "System.Int16", "System.UInt16", "System.Int32", "System.UInt32",
        "System.Int64", "System.UInt64", "System.Single", "System.Double", "System.Decimal", "System.Guid", "System.DateTime", "System.DateTimeOffset",
        "System.DateOnly", "System.TimeOnly", "System.Uri",
    };
}

/// <summary>What a body is written as at its root.</summary>
internal enum VendorBodyRoot
{
    Object,
    Collection,
    Converted,
}
