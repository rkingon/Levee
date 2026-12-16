using System.Net;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A keyed action's key as the vendor is sent it: made of the send id and the operation's scope, so tenants sharing one vendor account never name each other's sends.</summary>
public sealed partial class ProviderTests
{
    [Fact]
    public async Task Two_scopes_with_an_equal_send_id_reach_the_vendor_as_two_keys_and_a_retry_in_one_repeats_its_own()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, Charged).Then(HttpStatusCode.OK, Charged).Then(HttpStatusCode.OK, Charged);
        var vendor = Vendor();

        var first = await In("acme", () => vendor.OrderAsync(Ordered, "order-paid:7", Ct));
        var again = await In("acme", () => vendor.OrderAsync(Ordered, "order-paid:7", Ct));
        var other = await In("globex", () => vendor.OrderAsync(Ordered, "order-paid:7", Ct));

        Assert.All([first, again, other], r => Assert.True(r.IsSuccess, r.Error?.Message));
        var keys = _transport.Sent.Select(s => s.Key).ToList();
        Assert.Equal([KeyIn("acme", "order-paid:7"), KeyIn("acme", "order-paid:7"), KeyIn("acme", "order-paid:7"), KeyIn("globex", "order-paid:7")], keys);
        Assert.NotEqual(keys[0], keys[3]);
        Assert.DoesNotContain("order-paid:7", keys);
        Assert.All(keys, k => Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-8[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", k));
    }

    [Fact]
    public async Task Two_scopes_keys_differ_in_a_header_of_the_actions_naming_in_the_query_and_in_the_body()
    {
        for (var i = 0; i < 8; i++)
        {
            _transport.Then(HttpStatusCode.OK, Charged);
        }
        var vendor = Vendor();

        foreach (var scope in new[] { "acme:live", "acme:test" })
        {
            await In(scope, () => vendor.PayAsync("k-1", Ct));
            await In(scope, () => vendor.ChargeQueriedAsync("charges", "k-1", Ct));
            await In(scope, () => vendor.ChargeMemberedAsync(new KeyedCharge("p-1", "k-1"), "k-1", Ct));
            await In(scope, () => vendor.ChargeFormedAsync(new KeyedCharge("p-1", "k-1"), "k-1", Ct));
        }

        var sent = _transport.Sent.ToList();
        Assert.Equal(8, sent.Count);
        foreach (var (at, scope) in new[] { (0, "acme:live"), (4, "acme:test") })
        {
            var key = KeyIn(scope, "k-1");
            Assert.Equal(key, sent[at].PayKey);
            Assert.Equal($"https://vendor.test/v1/charges?idempotency_key={key}", sent[at + 1].Uri.AbsoluteUri);
            // The body as the action wrote it, the vendor's key in the member that carried the send id.
            Assert.Equal($$"""{"part_number":"p-1","request_id":"{{key}}"}""", sent[at + 2].Body);
            Assert.Equal($"part_number=p-1&request_id={key}", sent[at + 3].Body);
        }
        Assert.NotEqual(sent[0].PayKey, sent[4].PayKey);
    }

    [Fact]
    public async Task A_send_id_that_isnt_well_formed_text_is_refused_before_anything_is_sent_since_its_key_would_be_anothers()
    {
        _transport.Then(HttpStatusCode.OK, Charged);

        var typed = await Assert.ThrowsAsync<ArgumentException>(() => In("acme", () => Vendor().OrderAsync(Ordered, "order-paid:\uD800", Ct)));
        var sdk = await Assert.ThrowsAsync<ArgumentException>(() => Charging(() => new PayApi(PayClient(), new PaySdk(PayClient().Transport())).ChargeAsync("send-\uDC00", Ct)));
        await In("acme", () => Vendor().OrderAsync(Ordered, "order-paid:�", Ct));

        Assert.StartsWith("A send id is well-formed text", typed.Message, StringComparison.Ordinal);
        Assert.StartsWith("A send id is well-formed text", sdk.Message, StringComparison.Ordinal);
        Assert.Equal([KeyIn("acme", "order-paid:�")], _transport.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task Unscoped_keys_send_the_send_id_itself_and_switching_them_off_is_a_new_key()
    {
        _transport.Then(HttpStatusCode.OK, Charged).Then(HttpStatusCode.OK, Charged);

        await In("acme", () => Vendor(o => o.UnscopedKeys = true).OrderAsync(Ordered, "order-paid:7", Ct));
        await In("acme", () => Vendor().OrderAsync(Ordered, "order-paid:7", Ct));

        Assert.Equal(["order-paid:7", KeyIn("acme", "order-paid:7")], _transport.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task A_keyed_send_with_no_keyring_is_refused_before_anything_is_sent_unless_its_keys_are_unscoped()
    {
        _transport.Then(HttpStatusCode.OK, Charged);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => In("acme", () => Vendor(keyring: false).OrderAsync(Ordered, "order-paid:7", Ct)));
        var unscoped = await In("acme", () => Vendor(o => o.UnscopedKeys = true, keyring: false).OrderAsync(Ordered, "order-paid:7", Ct));

        Assert.StartsWith("vendor order is keyed, and its key is made under the installation's secret, which nothing registered here reads", refused.Message, StringComparison.Ordinal);
        Assert.True(unscoped.IsSuccess, unscoped.Error?.Message);
        Assert.Equal(["order-paid:7"], _transport.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task A_secret_that_cant_be_read_sends_nothing()
    {
        var vendor = Vendor(more: s => s.AddSingleton<IVendorKeyring>(new UnreadableSecret()));

        var sent = await In("acme", () => vendor.OrderAsync(Ordered, "order-paid:7", Ct));

        Assert.Equal(LeveeErrors.StoreUnavailable, sent.Error?.Code);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public void A_key_is_made_as_it_always_has_been()
    {
        // Every key a vendor holds was made this way: a change here is a new act for every send in flight.
        byte[] secret = [.. Enumerable.Range(0, 32).Select(b => (byte)b)];
        Assert.Equal("9e9a1a96-869b-895e-98e3-9ea1c0f1b650", VendorKey.Of(secret, new WorkScope("acme", ReadOnly: false), "order-paid:7"));
        Assert.Equal("6354aaa3-4882-8f60-8695-7419326e0a5e", VendorKey.Of(secret, new WorkScope("acme:live", ReadOnly: true), "order-paid:7"));
        Assert.Equal("4d223de7-35fc-838a-89fe-a463af808121", VendorKey.Of(secret, new WorkScope("acme:test", ReadOnly: false), "order-paid:7"));
        Assert.Equal("d806de6f-4e16-81f7-a197-e18460860e2a", VendorKey.Of(secret, new WorkScope(null, ReadOnly: false) { Parent = "org-1" }, "order-paid:7"));
        Assert.Equal("f9019e41-ce30-853e-a3d7-8a72bf5c9ca7", VendorKey.Of(secret, new WorkScope(null, ReadOnly: false) { Unscoped = true }, "order-paid:7"));
        Assert.Equal("26e0ad3a-a249-8817-9d5f-6035614bd125", VendorKey.Of(secret, new WorkScope(null, ReadOnly: false), "order-paid:7"));
    }

    [Fact]
    public void A_send_holding_none_one_holder_and_every_holder_are_three_keys()
    {
        byte[] secret = [.. Enumerable.Range(0, 32).Select(b => (byte)b)];
        var none = VendorKey.Of(secret, new WorkScope("acme", ReadOnly: false), "order-paid:7");
        var held = VendorKey.Of(secret, new WorkScope("acme", ReadOnly: false) { Holder = "agent-7" }, "order-paid:7");
        var every = VendorKey.Of(secret, new WorkScope("acme", ReadOnly: false) { EveryHolder = true }, "order-paid:7");

        Assert.Equal("9e9a1a96-869b-895e-98e3-9ea1c0f1b650", none);
        Assert.Equal(3, new[] { none, held, every }.Distinct().Count());
        Assert.Equal("0080d909-9c53-859b-8c06-8c6f79182666", every);
    }

    private static string KeyIn(string scope, string sendId) => VendorKey.Of(FixedVendorKeyring.Testing.Secret, new WorkScope(scope, ReadOnly: false), sendId);

    /// <summary>In the handler of an operation that acts outside the platform, in <paramref name="scope"/>.</summary>
    private static async Task<T> In<T>(string scope, Func<Task<T>> send)
    {
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", scope), LeveeComposition.Catalog.Find("probe.charge")!, new WorkScope(scope, ReadOnly: false),
            DateTimeOffset.UnixEpoch)))
        {
            return await send();
        }
    }

    private sealed class UnreadableSecret : IVendorKeyring
    {
        public Task<Result<byte[]>> SecretAsync(ICallContext call, CancellationToken ct) =>
            Task.FromResult<Result<byte[]>>(Error.Unavailable(LeveeErrors.StoreUnavailable, "The store is down."));
    }
}
