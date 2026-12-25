using System.Net.Mail;
using System.Reflection;

namespace Levee;

/// <summary>
/// One of a person's verified addresses: <see cref="Address"/> in the form sign-in keeps it (an email lower-cased, a phone
/// number its <c>+</c> and digits), and how it's held (<see cref="Verification"/>). Its <see cref="Kind"/> is its form's: an
/// address with an <c>@</c> is an email, any other a phone number.
/// </summary>
public sealed record VerifiedAddress([property: Personal] string Address, AddressVerification Verification)
{
    /// <summary>An email where the address has an <c>@</c>, a phone number where it doesn't.</summary>
    public AddressKind Kind => Address.Contains('@', StringComparison.Ordinal) ? AddressKind.Email : AddressKind.Phone;
}

/// <summary>What an address is: an email, or a phone number.</summary>
public enum AddressKind
{
    Email,
    Phone,
}

/// <summary>How a verified address is held.</summary>
public enum AddressVerification
{
    /// <summary>
    /// Confirmed on the person's account, which alone holds it so: by a code sent to it, or made so by the Tool
    /// (<c>LeveeIdentitySetup.PersonAsync</c>).
    /// </summary>
    Confirmed,

    /// <summary>
    /// The word of a provider the app trusts (an external login's <c>EmailVouchedBy</c>, another provider's token): two people's
    /// logins may vouch for the same one.
    /// </summary>
    Vouched,
}

/// <summary>
/// The calling person's verified addresses, typed, from what the Host signs people in with (Levee.Identity's accounts, another
/// provider's token, a test's book): asked from a handler, for the person sending it, never anyone named.
/// </summary>
[Brief("A person's own verified email or phone (a profile's row, a vendor's check of a number they proved)",
    Shape = "ICallerAddresses in the handler: (await addresses.MineAsync(ct)).FirstOrDefault(a => a.Kind == AddressKind.Phone)?.Address, Verification Confirmed or Vouched; sent by the person (an IMemberPrincipal), from a read that isn't [Cached] (LEVEE162).",
    Index = "`ICallerAddresses.MineAsync` in the handler",
    Doc = "docs/security.md#A caller's own addresses")]
public interface ICallerAddresses
{
    /// <summary>
    /// The verified addresses of the person sending the operation, each once (confirmed over vouched): from its handler, sent by a
    /// person (<see cref="IMemberPrincipal"/>), never in a <c>[Cached]</c> read or one sent from inside one, since what verifies an
    /// address commits in no partition a kept answer is dropped by.
    /// </summary>
    Task<IReadOnlyList<VerifiedAddress>> MineAsync(CancellationToken ct);
}

/// <summary>
/// Who holds an address confirmed on their account: Levee.Identity's accounts, for the platform's own caller alone, never an
/// address only vouched for. Answered where the Host activates sign-in's Host side (<c>o.Identity</c> in <c>AddLeveeHost</c>), refused at its call
/// in a process that doesn't; on another provider, that provider's own directory is it.
/// </summary>
[Brief("Who holds an email or phone number, for the platform's own work (suppression by address, a support lookup)",
    Shape = "IAddressHolders in the handler of an [Operation(..., Platform = true, Internal = true)] the system, staff or the platform's client sends: await holders.HolderAsync(address, ct) is { } subject; never in a [Cached] read (LEVEE162). Levee.Identity's.",
    Index = "`IAddressHolders.HolderAsync` in a platform operation",
    Doc = "docs/security.md#Who holds an address")]
public interface IAddressHolders
{
    /// <summary>
    /// The subject of the one account holding <paramref name="address"/> confirmed (an email, or a phone number of <c>+</c> and
    /// digits, compared as sign-in keeps it); null where none does, it's only vouched for, or it's no address. From the handler of
    /// an internal platform operation (<c>Platform = true, Internal = true</c>) sent by the system, staff or the platform's client, never in a
    /// <c>[Cached]</c> read.
    /// </summary>
    Task<string?> HolderAsync(string address, CancellationToken ct);
}

/// <summary>Address holders where the process signs no one in: every call refused with where they're answered.</summary>
internal sealed class UnservedAddressHolders(CurrentOperation current) : IAddressHolders
{
    public Task<string?> HolderAsync(string address, CancellationToken ct) =>
        throw new InvalidOperationException(AddressChecks.HoldersUnserved.Format(current.Context?.Descriptor.Name ?? "An operation"));
}

/// <summary>The caller's addresses from the registered provider, in sign-in's form.</summary>
internal sealed class CallerAddresses(CurrentOperation current, IServiceProvider services) : ICallerAddresses
{
    public async Task<IReadOnlyList<VerifiedAddress>> MineAsync(CancellationToken ct)
    {
        var context = AddressReads.Running(current, "ICallerAddresses.MineAsync");
        if (context.Principal is not IMemberPrincipal)
        {
            throw new InvalidOperationException(AddressChecks.NotAPerson.Format(context.Descriptor.Name, context.Principal.GetType().Name));
        }
        var provider = services.GetService(typeof(IVerifiedAddresses)) as IVerifiedAddresses
            ?? throw new InvalidOperationException(AddressChecks.NoVerifiedAddresses.Format(context.Descriptor.Name));
        var held = await provider.OfAsync(new VerifiedAddressRequest(context.Principal), ct);
        return Addresses.Typed(held);
    }
}

/// <summary>What every address read holds to: a handler running, and no kept read it's part of.</summary>
internal static class AddressReads
{
    public static OperationContext Running(CurrentOperation current, string read)
    {
        var context = AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(AddressChecks.OutsideHandler.Format(read));
        for (var sent = context; sent is not null; sent = sent.PartOf)
        {
            if (sent.Descriptor.Cached is not null)
            {
                throw new InvalidOperationException(AddressChecks.Cached.Format(context.Descriptor.Name, read, sent.Descriptor.Name));
            }
        }
        return context;
    }

    /// <summary>
    /// The platform's own caller, by what it is, never by what it says of itself (<see cref="Principal.Kind"/>): the platform
    /// acting on its own, a job it enqueued unconfined, or a record Levee's sign-in makes for staff or the platform's client.
    /// </summary>
    public static bool Platforms(Principal principal) => principal switch
    {
        SystemPrincipal => true,
        JobPrincipal job => job is { System: true, Member: false, Guest: false } && string.IsNullOrWhiteSpace(job.Scope),
        IMemberPrincipal or IScopedPrincipal or IParentScopedPrincipal => false,
        _ => principal.GetType().GetCustomAttribute<SignedInAttribute>() is { Caller: Caller.Staff or Caller.Platform },
    };
}

/// <summary>
/// An address in each form Levee compares it in. <see cref="Canonical"/> is what an invitation and a staff grant match: an email
/// trimmed and upper-cased, a phone number its leading <c>+</c> and digits. <see cref="SignIn"/> is what sign-in keeps and a
/// typed read answers: an email lower-cased, a phone number its <c>+</c> and digits, typed only of <c>+</c>, digits and the
/// punctuation people write a number with, so text around digits never reads as one.
/// </summary>
internal static class Addresses
{
    public static string? Canonical(string? address)
    {
        var trimmed = address?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }
        if (trimmed.Contains('@', StringComparison.Ordinal))
        {
            return trimmed.Length <= 254 && MailAddress.TryCreate(trimmed, out var mail) && mail.Address == trimmed
                && mail.Host.Length > 0 && !trimmed.Any(char.IsWhiteSpace)
                ? trimmed.ToUpperInvariant()
                : null;
        }
        var phone = Unpunctuated(trimmed);
        return phone is ['+', .. var digits] && digits.Length is >= 8 and <= 15 && digits.All(char.IsAsciiDigit) ? phone : null;
    }

    /// <summary>An address shown to someone who may not hold it: an email's first character and its domain, a phone number's last two digits.</summary>
    public static string Masked(string address)
    {
        var at = address.LastIndexOf('@');
        return at > 0 ? address[0] + "***" + address[at..] : address.Length > 4 ? address[..2] + new string('*', address.Length - 4) + address[^2..] : "***";
    }

    /// <summary>The address in sign-in's form, an <c>@</c> making it an email; null when it's neither.</summary>
    public static (AddressKind Kind, string Address)? SignIn(string? typed)
    {
        var text = typed?.Trim() ?? "";
        if (text.Contains('@', StringComparison.Ordinal))
        {
            return Email(text) is { } email ? (AddressKind.Email, email) : null;
        }
        if (!text.StartsWith('+'))
        {
            return null;
        }
        var digits = Unpunctuated(text[1..]);
        return digits.Length is >= 8 and <= 15 && digits.All(char.IsAsciiDigit) ? (AddressKind.Phone, "+" + digits) : null;
    }

    /// <summary>An email as sign-in keeps it, lower-cased; null when it isn't one.</summary>
    public static string? Email(string? typed)
    {
        var text = typed?.Trim() ?? "";
        return text.Length is > 3 and <= 254 && MailAddress.TryCreate(text, out var address) && address.Address == text ? text.ToLowerInvariant() : null;
    }

    /// <summary>A provider's answers in sign-in's form, each address once, confirmed over vouched; an answer of neither form dropped.</summary>
    public static IReadOnlyList<VerifiedAddress> Typed(IEnumerable<VerifiedAddress> held)
    {
        Dictionary<string, VerifiedAddress> typed = new(StringComparer.Ordinal);
        foreach (var address in held)
        {
            if (address is null || SignIn(address.Address) is not { Address: var form })
            {
                continue;
            }
            if (!typed.TryGetValue(form, out var kept) || kept.Verification == AddressVerification.Vouched)
            {
                typed[form] = address with { Address = form };
            }
        }
        return [.. typed.Values];
    }

    private static string Unpunctuated(string text) => string.Concat(text.Where(c => c is not (' ' or '-' or '.' or '(' or ')')));
}

internal static class AddressChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck HoldersUnserved = new(Area,
        "{0} asked IAddressHolders who holds an address in a process that signs no one in: the accounts are the identity provider's, read where the Host "
        + "activates Levee.Identity's Host side. Fix: serve the operation from the Host that serves sign-in, referencing Levee.Identity.Host, " + HostComposition.SignIn + "; "
        + "on another provider, register its own directory as IAddressHolders.");

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "{0} was called outside an operation's handler (an access policy, an admission, a task left running), where no caller is the operation's. "
        + "Fix: call it in the handler of the operation that needs the address, awaited before it returns.");

    public static readonly RunTimeCheck Cached = new(Area,
        "{0} called {1} in a [Cached] read ({2}), and what verifies an address (a code redeemed, a provider's word) commits in no partition a kept answer is dropped by, so the answer would outlive it. "
        + "Fix: take [Cached] off {2}, or read the address in an operation of its own that isn't kept.");

    public static readonly RunTimeCheck NotAPerson = new(Area,
        "{0} asked ICallerAddresses for its caller's addresses as {1}, which isn't a person: only a person has verified addresses of their own. "
        + "Fix: send it as the member the Host made from the token (LeveeSignIn.Principal); for another subject's, the platform asks IAddressHolders from a platform operation.");

    public static readonly RunTimeCheck NotThePlatform = new(Area,
        "{0} asked IAddressHolders who holds an address {1}: who holds an address is the platform's own to ask, never a person's or a tenant's client's, whatever the access policy grants. "
        + "Fix: ask it from an operation declared [Operation(..., Platform = true, Internal = true)] that the system, staff ([SignedIn(Caller.Staff)]) or the platform's client ([SignedIn(Caller.Platform)]) sends.");

    public static readonly RunTimeCheck NoVerifiedAddresses = new(Area,
        "{0} needs the calling person's verified addresses, and no IVerifiedAddresses is registered. "
        + "Fix: sign people in with Levee.Identity (" + HostComposition.SignIn + " registers it), or read them from the caller the Host makes from another provider's token, "
        + "services.AddLeveeVerifiedAddresses<YourMember>(m => [m.<YourVerifiedEmail>]), its record carrying only addresses the provider verified.");
}
