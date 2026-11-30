namespace Levee.Web;

/// <summary>
/// One value Development's sign-in asks for, the app's to name: <see cref="Name"/> is the claim the Host's mapping reads,
/// as the identity provider's token carries it (<c>sub</c>, <c>tenant</c>, <c>org</c>), and the form's field.
/// </summary>
public sealed class DevelopmentSignInField
{
    /// <param name="name">The claim's name, and the form field's: letters, digits and <c>_ - . :</c>, starting with a letter.</param>
    /// <param name="label">What the form calls it; the name when null.</param>
    /// <param name="value">What the form holds before anyone types, so signing in is one click.</param>
    public DevelopmentSignInField(string name, string? label = null, string? value = null)
    {
        if (string.IsNullOrEmpty(name) || !char.IsAsciiLetter(name[0]) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':')
            || name.Equals("returnUrl", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"'{name}' isn't a Development sign-in field's name. Fix: name it as the claim the Host reads, "
                + "letters, digits and _ - . : starting with a letter (sub, tenant, org_id), never returnUrl.", nameof(name));
        }
        Name = name;
        Label = string.IsNullOrWhiteSpace(label) ? name : label;
        Value = value;
    }

    /// <summary>The claim the Host's mapping reads, and the form field's name.</summary>
    public string Name { get; }

    /// <summary>What the form calls it.</summary>
    public string Label { get; }

    /// <summary>What the form holds before anyone types.</summary>
    public string? Value { get; }
}
