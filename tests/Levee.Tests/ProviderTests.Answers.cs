using System.Net;
using System.Text;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Tests;

public sealed partial class ProviderTests
{
    [Theory]
    [InlineData("""{"price":1.5}""", "a required member missing")]
    [InlineData("""{"part_number":null,"price":1.5}""", "null where the record has none")]
    [InlineData("""{"part_number":"p","price":"1.5"}""", "a number as a string")]
    [InlineData("""{"part_number":"p","part_number":"q","price":1.5}""", "a member twice")]
    [InlineData("<html>maintenance</html>", "what isn't JSON")]
    [InlineData("null", "null")]
    public async Task An_answer_that_isnt_its_record_is_unexpected_and_repeating_it_cant_help(string body, string _)
    {
        _transport.Then(HttpStatusCode.OK, body);

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ProviderUnexpectedResponse, false), (quote.Error!.Kind, quote.Error.Code, quote.Error.Transient));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task An_answer_is_read_up_to_its_cap_and_past_it_is_unexpected_and_never_tried_again()
    {
        var at = $$"""{"part_number":"{{new string('p', 1000)}}","price":1}""";
        _transport.Then(HttpStatusCode.OK, at).Then(HttpStatusCode.OK, at + new string(' ', 100));
        var vendor = Vendor(o => o.MaxAnswerBytes = Encoding.UTF8.GetByteCount(at));

        var read = await vendor.LookupAsync("p", Ct);
        var over = await vendor.LookupAsync("p", Ct);

        Assert.True(read.IsSuccess);
        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ProviderUnexpectedResponse, false), (over.Error!.Kind, over.Error.Code, over.Error.Transient));
        Assert.Contains($"over {Encoding.UTF8.GetByteCount(at)} bytes", over.Error.Message, StringComparison.Ordinal);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task An_answer_that_names_no_length_is_read_only_so_far()
    {
        var read = 0L;
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Endless(n => read += n)) }));

        var quote = await Vendor(o => o.MaxAnswerBytes = 64 * 1024).LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, quote.Error!.Code);
        Assert.InRange(read, 64 * 1024, 128 * 1024);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_body_that_only_writes_itself_and_names_no_length_is_held_to_the_cap_as_it_writes()
    {
        var written = 0L;
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new Writing(n => written += n) }));

        var quote = await Vendor(o => o.MaxAnswerBytes = 64 * 1024).LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, quote.Error!.Code);
        Assert.InRange(written, 64 * 1024, 128 * 1024);
    }

    /// <summary>Content that serializes itself without end and can't say its length.</summary>
    private sealed class Writing(Action<int> wrote) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            var chunk = new byte[4096];
            while (true)
            {
                await stream.WriteAsync(chunk);
                wrote(chunk.Length);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task A_body_a_handler_of_the_apps_answers_is_held_to_the_cap_too()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":1}""");

        var quote = await Vendor(o => o.MaxAnswerBytes = 1024, client: c => c.AddHttpMessageHandler(() => new Inflating())).LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, quote.Error!.Code);
    }

    [Fact]
    public async Task A_body_a_handler_of_the_apps_answers_that_stalls_is_the_attempts_failure()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":1}""");

        var quote = await Vendor(o => (o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(50), 0),
            client: c => c.AddHttpMessageHandler(() => new Stalling())).LookupAsync("p", Ct);

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (quote.Error!.Code, quote.Error.Transient));
    }

    /// <summary>A handler of the app's whose body never arrives.</summary>
    private sealed class Stalling : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            response.Content = new StreamContent(new Hanging());
            return response;
        }
    }

    private sealed class Hanging : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_billed_answer_past_the_cap_is_recorded_as_the_vendor_answered_it()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, $$"""{"part_number":"{{new string('p', 2000)}}","price":2}""");

        var quote = await Charging(() => Vendor(o => o.MaxAnswerBytes = 1024, more: s => s.AddSingleton<IBilledSendLedger>(ledger)).QuoteAsync("p", Ct));

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, quote.Error!.Code);
        var (_, end) = Assert.Single(ledger.Ended);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 200, null, MayHaveReached: true, Attempts: 1), end);
    }

    [Theory]
    [InlineData(1023L)]
    [InlineData(256L * 1024 * 1024 + 1)]
    public void A_cap_out_of_bounds_stops_the_registration(long cap)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Vendor>(
            http => http.BaseAddress = new Uri("https://vendor.test/"), o => o.MaxAnswerBytes = cap));

        Assert.Contains("1 KiB to 256 MiB", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A body that never ends, telling how much of it was read.</summary>
    private sealed class Endless(Action<int> read) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)' ', offset, count);
            read(count);
            return count;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A handler of the app's that answers past the wire with a body of its own making.</summary>
    private sealed class Inflating : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            response.Content = new StringContent($$"""{"part_number":"{{new string('p', 4096)}}","price":1}""", Encoding.UTF8, "application/json");
            return response;
        }
    }

    [Fact]
    public async Task A_status_the_action_doesnt_read_is_unexpected()
    {
        _transport.Then(HttpStatusCode.Unauthorized, """{"message":"bad key"}""");

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, quote.Error!.Code);
        Assert.Contains("401", quote.Error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bad key", quote.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_action_reads_its_own_statuses_into_the_vendors_records()
    {
        _transport.Then(HttpStatusCode.NotFound).Then(HttpStatusCode.UnprocessableEntity, """{"message":"discontinued"}""").Then(HttpStatusCode.Conflict);
        var vendor = Vendor();

        var none = await vendor.FindAsync("p", Ct);
        var refused = await vendor.FindAsync("p", Ct);
        var other = await vendor.FindAsync("p", Ct);

        Assert.Null(none.Value);
        Assert.Equal(("part.refused", "discontinued"), (refused.Error!.Code, refused.Error.Message));
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, other.Error!.Code);
    }

    [Fact]
    public async Task An_action_reads_a_header_and_a_bodiless_answer()
    {
        _transport.Then(HttpStatusCode.Created, with: r => r.Headers.Location = new Uri("https://vendor.test/v1/carts/9")).Then(HttpStatusCode.NoContent);
        var vendor = Vendor();

        var cart = await Charging(() => vendor.CreateAsync("cart-1", Ct));
        var forgotten = await Charging(() => vendor.ForgetAsync("o-1", Ct));

        Assert.Equal("https://vendor.test/v1/carts/9", cart.Value);
        Assert.Equal(Unit.Value, forgotten.Value);
        Assert.Equal([null, null], _transport.Sent.Select(s => s.Body));
    }

    [Fact]
    public async Task A_body_its_record_wont_read_tells_neither_the_caller_nor_the_log_what_it_held()
    {
        _transport.Then(HttpStatusCode.OK, """{"by_email":{"ada@example.com":"not a number"}}""")
            .Then(HttpStatusCode.OK, """{"value":"sk_live_4242"}""");
        var vendor = Vendor();

        var prices = await vendor.PricesAsync(Ct);
        var token = await vendor.TokenAsync(Ct);

        Assert.All([prices.Error!, token.Error!], e =>
        {
            Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, e.Code);
            Assert.DoesNotContain("ada@example.com", e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("sk_live", e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("$", e.Message, StringComparison.Ordinal);
        });
        Assert.Contains(_logs.Entries, e => e.Message.Contains("isn't its Prices: JsonException (call", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, e => e.Message.Contains("isn't its Token: ArgumentException (call", StringComparison.Ordinal));
    }

    /// <summary>
    /// Whatever reading a vendor's body throws, of whatever kind (a record's constructor refusing a value), is answered as an
    /// answer not read: it never escapes to the dispatcher, whose log of a bug would quote it.
    /// </summary>
    [Fact]
    public async Task A_record_that_refuses_what_it_was_sent_with_any_exception_is_an_answer_not_read_never_a_thrown_message()
    {
        _transport.Then(HttpStatusCode.OK, """{"holder":"al"}""");

        var badge = await Vendor().BadgeAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, badge.Error!.Code);
        Assert.DoesNotContain("al is", badge.Error.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, e => e.Message.Contains("isn't its Badge: InvalidOperationException (call", StringComparison.Ordinal));
        Assert.All(_logs.Written, w => Assert.DoesNotContain("too short", w, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refusal_the_action_reads_is_the_vendor_answering_as_documented_not_failing()
    {
        _transport.Then(HttpStatusCode.UnprocessableEntity, """{"message":"discontinued"}""");

        await Vendor().FindAsync("p", Ct);

        var ended = Assert.Single(_logs.Entries, e => e.Message.Contains("failed with", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, ended.Level);
        Assert.Contains("failed with part.refused", ended.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_an_actions_read_throws_is_its_own_bug_never_the_vendors_failure()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        await Assert.ThrowsAsync<IOException>(() => Vendor().FaultyAsync(Ct));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_body_an_actions_own_read_reads_is_one_of_the_vendors_records_too()
    {
        _transport.Then(HttpStatusCode.OK, "\"ada@example.com\"");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor().TextAsync(Ct));

        Assert.Contains("String is sent or read as a vendor's body", thrown.Message, StringComparison.Ordinal);
    }
}
