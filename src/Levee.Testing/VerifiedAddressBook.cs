using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.Testing;

/// <summary>
/// The verified addresses a test gives each subject, in place of the provider's: what a pipeline test of an invitation's
/// acceptance (<c>Joins = Join.Invited</c>) or of <c>IInvitations.MineAsync</c> sends through, with no provider and no request.
/// </summary>
public sealed class VerifiedAddressBook : IVerifiedAddresses
{
    private readonly ConcurrentDictionary<string, string[]> _addresses = new(StringComparer.Ordinal);

    internal VerifiedAddressBook()
    {
    }

    /// <summary><paramref name="subject"/> holds <paramref name="addresses"/> verified, in place of any given before.</summary>
    public VerifiedAddressBook Verify(string subject, params string[] addresses)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentNullException.ThrowIfNull(addresses);
        _addresses[subject] = [.. addresses];
        return this;
    }

    Task<IReadOnlyList<string>> IVerifiedAddresses.OfAsync(VerifiedAddressRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult<IReadOnlyList<string>>(_addresses.TryGetValue(request.Subject, out var held) ? held : []);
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
