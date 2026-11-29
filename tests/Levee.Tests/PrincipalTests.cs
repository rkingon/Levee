using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A principal names someone: the audit records its subject as it is, so a blank one is refused as it's made.</summary>
public sealed class PrincipalTests
{
    public static TheoryData<string> Blank() => new() { null!, "", " ", "\t\n" };

    public static IEnumerable<Func<string, Principal>> Kinds() =>
    [
        s => new Member(s, "acme"),
        s => new Key(s, "acme"),
        s => new JobPrincipal(s, System: false, "acme"),
        s => new SystemPrincipal(s),
        s => new Member("ada", "acme") with { Subject = s },
    ];

    [Theory]
    [MemberData(nameof(Blank))]
    public void A_principal_of_any_kind_with_a_blank_subject_is_refused_with_the_fix(string subject)
    {
        Assert.All(Kinds(), make =>
        {
            var refused = Assert.ThrowsAny<ArgumentException>(() => make(subject));

            Assert.Contains("A principal was made with the subject", refused.Message, StringComparison.Ordinal);
            Assert.Contains("Fix: resolve a non-blank subject where the Host authenticates the caller, an opaque id", refused.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Anonymous_and_the_platform_run_and_are_audited_by_name()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();

        var asked = await dispatcher.SendAsync(new Echo("hi"), new AnonymousPrincipal(), CancellationToken.None);
        var reset = await dispatcher.SendAsync(new Remember("acme", "milk", "1234"), new SystemPrincipal("nightly"), CancellationToken.None);

        // Anonymous is answered as before: for what needs a caller, by its lack of credentials, never as a principal refused.
        Assert.Equal("anonymous", new AnonymousPrincipal().Subject);
        Assert.Equal(ErrorKind.Unauthenticated, asked.Error?.Kind);
        Assert.True(reset.IsSuccess, reset.Error?.Message);
        Assert.Equal("nightly", Assert.Single(store.Audited).Subject);
    }
}
