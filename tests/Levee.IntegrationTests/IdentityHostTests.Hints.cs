using System.Net;
using System.Text.RegularExpressions;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;

namespace Levee.IntegrationTests;

/// <summary>
/// The address a client hints (<c>login_hint</c>) prefills the field of its kind on the sign-in page the authorization sends the
/// browser to: only for a code method the Host declares, only an address of that kind, and never more than a prefill.
/// </summary>
public sealed partial class IdentityHostTests
{
    [GeneratedRegex("<input id=\"(email|phone)\"(?:(?! value=)[^>])*(?: value=\"([^\"]*)\")?[^>]*>")]
    private static partial Regex CodeField();

    /// <summary>The sign-in page an authorization sends the browser to, and the value each code field shows: null where there's no field.</summary>
    private static async Task<(string? Email, string? Phone)> PrefilledAsync(HttpClient http, string authorize)
    {
        using var first = await http.GetAsync(authorize, Ct);
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        var login = new Uri(http.BaseAddress!, first.Headers.Location!);
        Assert.Equal("/Identity/Account/Login", login.AbsolutePath);
        var fields = CodeField().Matches(await http.GetStringAsync(login, Ct))
            .ToDictionary(m => m.Groups[1].Value, m => WebUtility.HtmlDecode(m.Groups[2].Value));
        return (fields.GetValueOrDefault("email"), fields.GetValueOrDefault("phone"));
    }

    private static string Hinted(string hint) => Authorization.New($"&login_hint={Uri.EscapeDataString(hint)}").Url;

    [Fact]
    public async Task A_hinted_address_prefills_the_field_of_its_kind_and_sends_nothing()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded);
        using var http = Client(app);
        var phone = Phone();
        var email = $"Ada.{Guid.NewGuid():N}@Example.test";

        var byEmail = await PrefilledAsync(http, Hinted(email));
        var byPhone = await PrefilledAsync(http, Hinted($"{phone[..2]} ({phone[2..5]}) {phone[5..8]}-{phone[8..]}"));
        var plusInAnEmail = await PrefilledAsync(http, Hinted("+12345678@example.test"));
        var none = await PrefilledAsync(http, Authorization.New().Url);

        Assert.Equal((email.ToLowerInvariant(), ""), byEmail);
        Assert.Equal(("", phone), byPhone);
        // An @ makes it an email, whatever digits lead it.
        Assert.Equal(("+12345678@example.test", ""), plusInAnEmail);
        Assert.Equal(("", ""), none);
        Assert.False(Outbox.Codes.ContainsKey(email.ToLowerInvariant()) || Outbox.Codes.ContainsKey(phone), "A hint sent a code.");
    }

    [Theory]
    [InlineData("+call12345678")]
    [InlineData("(-+12345678)")]
    [InlineData("+1234+5678")]
    [InlineData("12345678901")]
    [InlineData("not an address")]
    public async Task A_hint_of_no_address_is_ignored(string hint)
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Seeded);
        using var http = Client(app);

        Assert.Equal(("", ""), await PrefilledAsync(http, Hinted(hint)));
    }

    [Fact]
    public async Task A_hint_for_a_method_the_Host_doesnt_declare_or_given_twice_is_ignored()
    {
        var db = await DatabaseAsync();
        await using var emailOnly = await HostAsync(db, Codes);
        await using var textOnly = await HostAsync(db, m => m.SmsCodes(code => new SendTextCode(code.Address, code.Code)));
        var phone = Phone();
        var email = Address();
        using var byEmailHost = Client(emailOnly);
        using var byTextHost = Client(textOnly);

        Assert.Equal(("", null), await PrefilledAsync(byEmailHost, Hinted(phone)));
        Assert.Equal((null, ""), await PrefilledAsync(byTextHost, Hinted(email)));
        Assert.Equal((null, ""), await PrefilledAsync(byTextHost, Hinted("+12345678@example.test")));
        Assert.Equal((null, ""), await PrefilledAsync(byTextHost, Authorization.New($"&login_hint={Uri.EscapeDataString(phone)}&login_hint={Uri.EscapeDataString(phone)}").Url));
        // A + left unencoded is a space in a query, so the hint is no phone number.
        Assert.Equal((null, ""), await PrefilledAsync(byTextHost, Authorization.New($"&login_hint={phone}").Url));
    }

    [Fact]
    public async Task A_third_party_clients_hint_prefills_its_sign_in_too()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: Seeded);
        using var http = Connector(app);
        var phone = Phone();

        var prefilled = await PrefilledAsync(http, Start().Authorize + $"&login_hint={Uri.EscapeDataString(phone)}");

        Assert.Equal(("", phone), prefilled);
    }
}
