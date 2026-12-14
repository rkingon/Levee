using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// A guest's move made at the end of the sign-in that carries it: after the authorization's decision and a third party's
/// consent, never before; and a code's proof kept for its own flow, so finishing never asks for a second code.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>
    /// The app's decision for the client admitting the person when the sign-in page answers and refusing them by the time the
    /// authorization asks: the authorization refuses, and nothing of the guest has moved.
    /// </summary>
    [Fact]
    public async Task A_decision_refusing_at_the_authorization_after_the_sign_in_page_answered_moves_nothing()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m =>
        {
            Guests(m.Passwords());
            Decided(m);
        });
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var account = await UserAsync(app, email, password);
        await ConfirmedAsync(app, account, email);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);

        using var signedIn = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", For("web")));
        Staffing.RefusedClients["web"] = true;
        HttpResponseMessage refused;
        try
        {
            refused = await MovedAsync(http, signedIn);
        }
        finally
        {
            Staffing.RefusedClients.TryRemove("web", out _);
        }

        using (refused)
        {
            Assert.NotNull(MoveOf(signedIn));
            Assert.Equal("access_denied", ClientError(refused));
        }
        Assert.Equal(["cancelled"], await MovesAsync(app, subject));
        await StillTheGuestAsync(app, http, guest, subject, stamp);
    }

    /// <summary>
    /// A third party's consent is the last step of a sign-in carrying a guest: asked of the person it proved, the guest's cookie
    /// still the browser's; denied, nothing moved; allowed, the guest moved before the grant.
    /// </summary>
    [Fact]
    public async Task A_consent_denied_moves_nothing_of_the_guest_its_sign_in_carried_and_one_allowed_moves_it_before_the_grant()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: m => Guests(m.Passwords()));
        using var http = Connector(app);
        var (email, password) = ($"ada.{Guid.NewGuid():N}@example.test", "Correct-horse-41");
        var ada = await UserAsync(app, email, password);
        await MemberAsync(db, "acme", ada, "owner");
        var guest = await GuestAsync(http);
        var subject = await SubjectOfAsync(http, guest);
        var stamp = await StampAsync(app, subject);

        async Task<HttpResponseMessage> ConsentAskedAsync(Flow flow)
        {
            using var first = await http.GetAsync(flow.Authorize, Ct);
            var back = System.Web.HttpUtility.ParseQueryString(At(first).Query)["ReturnUrl"]!;
            using var signedIn = await PostAsync(http, "Identity/Account/Login", "Password", ("Name", email), ("Password", password), ("ReturnUrl", back));
            Assert.NotNull(MoveOf(signedIn));
            return await http.GetAsync(At(signedIn).PathAndQuery.TrimStart('/'), Ct);
        }

        var deniedFlow = Start();
        using var denied = await AnswerAsync(http, await ConsentAskedAsync(deniedFlow), decision: "deny");
        Assert.Equal("access_denied", Returned(denied)["error"]);
        Assert.Equal(["cancelled"], await MovesAsync(app, subject));
        Assert.DoesNotContain(Outbox.Promotions.Keys, k => k.StartsWith(subject + "->", StringComparison.Ordinal));
        await StillTheGuestAsync(app, http, guest, subject, stamp);

        var allowedFlow = Start();
        using var allowed = await AnswerAsync(http, await ConsentAskedAsync(allowedFlow));
        var code = Returned(allowed)["code"]!;
        var tokens = await ExchangeAsync(http, allowedFlow, code);

        Assert.True(tokens.TryGetProperty("access_token", out _), tokens.ToString());
        Assert.Equal(["cancelled", "done"], await MovesAsync(app, subject));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{ada}"]);
    }

    /// <summary>
    /// A code verified for a sign-in carrying a guest whose answer was lost on its way back: the same flow, sent again with the
    /// same code, verifies again (its code spent once, never a second one sent), and its move is the same one.
    /// </summary>
    [Fact]
    public async Task A_code_whose_verification_answer_was_lost_verifies_again_for_its_own_flow_with_no_second_code()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var address = Address();
        using (var sent = await SendCodeAsync(http, address, For("web")))
        {
        }

        using var lost = await LostAsync(http, () => VerifyAsync(http, address));
        using var again = await VerifyAsync(http, address);
        using var finished = await MovedAsync(http, again);

        Assert.NotNull(MoveOf(lost));
        Assert.Equal(MoveOf(lost), MoveOf(again));
        Assert.Single(Outbox.Codes[address]);
        Assert.Null(ClientError(finished));
        Assert.StartsWith(Web, finished.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(["done"], await MovesAsync(app, subject));
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{await AccountOfAsync(app, address)}"]);
    }

    [Fact]
    public async Task A_codes_last_try_whose_answer_was_lost_verifies_again_for_its_own_flow()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Guests(m.Passwords()));
        using var http = Client(app);
        var subject = await SubjectOfAsync(http, await GuestAsync(http));
        var address = Address();
        using (var sent = await SendCodeAsync(http, address, For("web")))
        {
        }
        for (var wrong = 1; wrong < Levee.Identity.SignInCodeStore.Attempts; wrong++)
        {
            using var _ = await VerifyAsync(http, address, "000000" == Outbox.Last(address) ? "111111" : "000000");
        }

        using var lost = await LostAsync(http, () => VerifyAsync(http, address));
        using var again = await VerifyAsync(http, address);
        using var finished = await MovedAsync(http, again);

        Assert.NotNull(MoveOf(lost));
        Assert.Equal(MoveOf(lost), MoveOf(again));
        Assert.Single(Outbox.Codes[address]);
        Assert.Equal(["done"], await MovesAsync(app, subject));
    }
}
