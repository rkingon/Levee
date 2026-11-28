namespace Levee;

/// <summary>
/// What a vendor's body may be, by one definition compiled into LEVEE023 and into the provider client's check before a
/// send, so what the build allows and what's sent can't drift apart: a record class of the vendor's, or <c>Levee.Unit</c>
/// for nothing. A record's members are its constructor's, required as declared, so the strict wire holds the vendor to
/// them and the record is the vendor's schema; a value read whole (text, a <c>JsonElement</c>, a collection at the root)
/// holds the vendor to nothing, and a class's settable members to nothing it doesn't mark.
/// </summary>
internal static class VendorBodies
{
    public const string Unit = "Levee.Unit";

    /// <summary>Why, and the conventional shape: what LEVEE023 and the check before a send both say after naming the body.</summary>
    public const string Refusal =
        "a vendor's body is one of its records, whose members the provider's strict wire holds the vendor to (required, and null only where declared), "
        + "and this holds it to nothing of its own. Fix: declare the body as a record class of the vendor's, its members as the vendor names them "
        + "(internal sealed record AcmeQuote(string Part, string? Note)), and send or read that; a body with nothing to read is Unit";
}
