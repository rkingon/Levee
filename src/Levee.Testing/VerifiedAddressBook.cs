using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.Testing;

/// <summary>
/// The verified addresses a test gives each subject, in place of the provider's: what a pipeline test of an invitation's
/// acceptance (<c>Joins = Join.Invited</c>), of <c>IInvitations.MineAsync</c> or of <c>ICallerAddresses.MineAsync</c> sends
/// through, with no provider and no request.
/// </summary>
public sealed class VerifiedAddressBook : IVerifiedAddresses
{
    private readonly ConcurrentDictionary<string, string[]> _confirmed = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string[]> _vouched = new(StringComparer.Ordinal);

    internal VerifiedAddressBook()
    {
    }

    /// <summary>
    /// <paramref name="subject"/> holds <paramref name="addresses"/> confirmed on their account, as a code confirms one, in place
    /// of any confirmed before.
    /// </summary>
    public VerifiedAddressBook Verify(string subject, params string[] addresses) => Keep(_confirmed, subject, addresses);

    /// <summary>
    /// A provider the app trusts vouches for <paramref name="addresses"/> as <paramref name="subject"/>'s, in place of any vouched
    /// for before: another person may be vouched for the same one.
    /// </summary>
    public VerifiedAddressBook Vouch(string subject, params string[] addresses) => Keep(_vouched, subject, addresses);

    private VerifiedAddressBook Keep(ConcurrentDictionary<string, string[]> book, string subject, string[] addresses)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentNullException.ThrowIfNull(addresses);
        book[subject] = [.. addresses];
        return this;
    }

    Task<IReadOnlyList<VerifiedAddress>> IVerifiedAddresses.OfAsync(VerifiedAddressRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult<IReadOnlyList<VerifiedAddress>>([
            .. (_confirmed.TryGetValue(request.Subject, out var confirmed) ? confirmed : []).Select(a => new VerifiedAddress(a, AddressVerification.Confirmed)),
            .. (_vouched.TryGetValue(request.Subject, out var vouched) ? vouched : []).Select(a => new VerifiedAddress(a, AddressVerification.Vouched)),
        ]);
    }
}

public static class VerifiedAddressBookServiceCollectionExtensions
{
    /// <summary>
    /// Answers the verified addresses of what <paramref name="services"/> composes from a book the test fills, in place of any
    /// provider's (Levee.Identity's, which its sign-in matches staff grants and invitations against, too), and returns the book.
    /// </summary>
    public static VerifiedAddressBook AddLeveeVerifiedAddressBook(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var book = new VerifiedAddressBook();
        services.RemoveAll<IVerifiedAddresses>();
        services.AddSingleton<IVerifiedAddresses>(book);
        return book;
    }
}
