using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Tests;

/// <summary>S3 reached by AWS's own SDK, its transport the provider's pipeline: AWS's shape, its requests answered at the wire.</summary>
[Provider("aws_s3")]
internal sealed class S3Api(ProviderClient<S3Api> s3, IAmazonS3 sdk)
{
    private const string Bucket = "bucket";

    [ProviderAction("objects.put", Acts.Idempotently)]
    public Task<Result<PutObjectResponse>> PutAsync(string key, CancellationToken ct) =>
        s3.SendAsync<PutObjectResponse>(async t => await sdk.PutObjectAsync(new PutObjectRequest { BucketName = Bucket, Key = key, ContentBody = "hello" }, t), ct);

    [ProviderAction("objects.put.billed", Acts.Idempotently, Billed = true)]
    public Task<Result<PutObjectResponse>> PutBilledAsync(string key, CancellationToken ct) =>
        s3.SendAsync<PutObjectResponse>(async t => await sdk.PutObjectAsync(new PutObjectRequest { BucketName = Bucket, Key = key, ContentBody = "hello" }, t), ct);

    [ProviderAction("objects.head", Acts.Reads)]
    public Task<Result<GetObjectMetadataResponse?>> HeadAsync(string key, CancellationToken ct) =>
        s3.SendAsync<GetObjectMetadataResponse?>(async t =>
        {
            try
            {
                return await sdk.GetObjectMetadataAsync(Bucket, key, t);
            }
            catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
            {
                return Result<GetObjectMetadataResponse?>.Success(null);
            }
        }, ct);

    [ProviderAction("objects.get", Acts.Reads)]
    public Task<Result<string>> GetAsync(string key, CancellationToken ct) =>
        s3.SendAsync<string>(async t =>
        {
            using var got = await sdk.GetObjectAsync(Bucket, key, t);
            return await new StreamReader(got.ResponseStream).ReadToEndAsync(t);
        }, ct);

    /// <summary>Two SDK calls in one action's call: the second is never sent.</summary>
    [ProviderAction("objects.head.twice", Acts.Reads)]
    public Task<Result<GetObjectMetadataResponse>> HeadTwiceAsync(CancellationToken ct) =>
        s3.SendAsync<GetObjectMetadataResponse>(async t =>
        {
            await sdk.GetObjectMetadataAsync(Bucket, "a", t);
            return await sdk.GetObjectMetadataAsync(Bucket, "b", t);
        }, ct);

    /// <summary>An SDK call started in the action and left running past it, as a paginator enumerated later is.</summary>
    [ProviderAction("objects.head.later", Acts.Reads)]
    public Task<Result<Task<GetObjectMetadataResponse>>> HeadLaterAsync(Task gate, CancellationToken ct) =>
        s3.SendAsync<Task<GetObjectMetadataResponse>>(t => Task.FromResult(Result<Task<GetObjectMetadataResponse>>.Success(Later(gate, t))), ct);

    private async Task<GetObjectMetadataResponse> Later(Task gate, CancellationToken ct)
    {
        await gate;
        return await sdk.GetObjectMetadataAsync(Bucket, "k", ct);
    }

    [ProviderAction("objects.once", Acts.Once)]
    public Task<Result<PutObjectResponse>> PutOnceAsync(CancellationToken ct) =>
        s3.SendAsync<PutObjectResponse>(async t => await sdk.PutObjectAsync(new PutObjectRequest { BucketName = Bucket, Key = "k", ContentBody = "x" }, t), ct);

    /// <summary>An SDK call made outside any action: nothing declares it.</summary>
    public Task<PutObjectResponse> UndeclaredPutAsync(CancellationToken ct) =>
        sdk.PutObjectAsync(new PutObjectRequest { BucketName = Bucket, Key = "k", ContentBody = "x" }, ct);

    public Task<GetObjectMetadataResponse> UndeclaredHeadAsync(CancellationToken ct) => sdk.GetObjectMetadataAsync(Bucket, "k", ct);
}

/// <summary>AWS's hand-off: the SDK asks its factory for an HttpClient, and is handed the provider's transport.</summary>
internal sealed class S3Transport(ProviderClient<S3Api> s3) : HttpClientFactory
{
    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => s3.Transport();
}

/// <summary>A vendor's SDK over an <see cref="HttpClient"/> it's handed, as most take one: keyed by what it's handed or a key of its own, and retrying what it's told to.</summary>
internal sealed class PaySdk(HttpClient http, bool retries = false)
{
    public async Task<string> ChargeAsync(string? key, CancellationToken ct, HttpContent? content = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://pay.vendor.test/v1/charges") { Content = content ?? new StringContent("""{"amount":10}""", Encoding.UTF8, "application/json") };
            request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
            try
            {
                using var response = await http.SendAsync(request, ct);
                if (response.IsSuccessStatusCode)
                {
                    return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("id").GetString()!;
                }
                if (!retries || attempt > 1)
                {
                    throw new PayException(response.StatusCode);
                }
            }
            catch (Exception) when (retries && attempt == 1)
            {
                // Retried, as an SDK's own policy does, whatever it was answered.
            }
        }
    }
}

/// <summary>A vendor's SDK that checks the checksum the vendor sends after the body, in a trailer.</summary>
internal sealed class BalanceSdk(HttpClient http)
{
    public async Task<string> ChecksumAsync(CancellationToken ct)
    {
        using var response = await http.GetAsync("https://pay.vendor.test/v1/balance", ct);
        await response.Content.ReadAsByteArrayAsync(ct);
        return response.TrailingHeaders.TryGetValues("X-Checksum", out var sum) ? sum.Single() : "none";
    }
}

internal sealed class PayException(HttpStatusCode status) : Exception($"pay answered {(int)status}")
{
    public HttpStatusCode Status { get; } = status;
}

[Provider("pay")]
internal sealed class PayApi(ProviderClient<PayApi> pay, PaySdk sdk)
{
    public ProviderClient<PayApi> Client => pay;

    [ProviderAction("balance.deaf", Acts.Reads)]
    public Task<Result<string>> DeafAsync(DeafSdk deaf, CancellationToken ct) =>
        pay.SendAsync<string>(async _ => await deaf.BalanceAsync(), ct);

    /// <summary>The SDK's request started in the action and left on its way as the action returns.</summary>
    [ProviderAction("balance.deaf.later", Acts.Reads, Billed = true)]
    public Task<Result<Task<string>>> DeafLaterAsync(DeafSdk deaf, CancellationToken ct) =>
        pay.SendAsync<Task<string>>(_ => Task.FromResult(Result<Task<string>>.Success(deaf.BalanceAsync())), ct);

    [ProviderAction("balance.kept", Acts.Reads)]
    public Task<Result<bool>> KeptAsync(KeepsRequestSdk kept, CancellationToken ct) =>
        pay.SendAsync<bool>(async t => await kept.KeptAsync(t), ct);

    [ProviderAction("charges.create", Acts.ByKey)]
    public Task<Result<string>> ChargeAsync(string sendId, CancellationToken ct) =>
        pay.SendAsync<string>(async (key, t) => await sdk.ChargeAsync(key, t), sendId, ct);

    /// <summary>The SDK keys it by a key of its own, made per call.</summary>
    [ProviderAction("charges.sdk_keyed", Acts.ByKey)]
    public Task<Result<string>> SdkKeyedAsync(string sendId, CancellationToken ct) =>
        pay.SendAsync<string>(async (_, t) => await sdk.ChargeAsync(null, t), sendId, ct);

    /// <summary>The SDK handed the send id itself, not the key the vendor is sent.</summary>
    [ProviderAction("charges.send_id_keyed", Acts.ByKey)]
    public Task<Result<string>> SendIdKeyedAsync(string sendId, CancellationToken ct) =>
        pay.SendAsync<string>(async (_, t) => await sdk.ChargeAsync(sendId, t), sendId, ct);

    [ProviderAction("balance.read", Acts.Reads)]
    public Task<Result<string>> ChecksumAsync(BalanceSdk balance, CancellationToken ct) =>
        pay.SendAsync<string>(async t => await balance.ChecksumAsync(t), ct);

    [ProviderAction("charges.keyless", Acts.ByKey)]
    public Task<Result<string>> KeylessAsync(CancellationToken ct) =>
        pay.SendAsync<string>(async t => await sdk.ChargeAsync(null, t), ct);

    [ProviderAction("charges.find", Acts.Reads, Billed = true)]
    public Task<Result<string>> FindAsync(CancellationToken ct) =>
        pay.SendAsync<string>(async t =>
        {
            try
            {
                return await sdk.ChargeAsync("find", t);
            }
            catch (PayException e) when (e.Status == HttpStatusCode.Forbidden)
            {
                return Error.Forbidden("pay.denied", "Pay denies it.");
            }
        }, ct);

    [ProviderAction("charges.read", Acts.Reads)]
    public Task<Result<string>> ReadAsync(HttpContent? content, CancellationToken ct) =>
        pay.SendAsync<string>(async t => await sdk.ChargeAsync("read", t, content), ct);

    /// <summary>The SDK's request started in the action, its upload still being read as the action returns.</summary>
    [ProviderAction("charges.read.later", Acts.Reads)]
    public Task<Result<Task<string>>> ReadLaterAsync(HttpContent content, CancellationToken ct) =>
        pay.SendAsync<Task<string>>(t => Task.FromResult(Result<Task<string>>.Success(sdk.ChargeAsync("read", t, content))), ct);

    [ProviderAction("charges.read.both", Acts.Reads)]
    public Task<Result<string[]>> ReadBothAsync(CancellationToken ct) =>
        pay.SendAsync<string[]>(async t => await Task.WhenAll(sdk.ChargeAsync("a", t), sdk.ChargeAsync("b", t)), ct);

    /// <summary>An action's SDK call that calls another action first: each request is its own action's.</summary>
    [ProviderAction("charges.read.nested", Acts.Reads)]
    public Task<Result<string>> ReadNestedAsync(CancellationToken ct) =>
        pay.SendAsync<string>(async t =>
        {
            await ReadAsync(null, t);
            return await sdk.ChargeAsync("nested", t);
        }, ct);
}

/// <summary>An upload whose bytes are written only once its gate opens, or never.</summary>
internal sealed class HeldUpload(Task gate) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => SerializeToStreamAsync(stream, context, default);

    protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"amount\":1}"), cancellationToken);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

/// <summary>A body that fails the test if it's ever read.</summary>
internal sealed class Unreadable : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => throw new InvalidOperationException("read");

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

public sealed partial class ProviderTests
{
    private const string PayCharged = """{"id":"ch_1"}""";

    private ServiceProvider Sdk<TClient>(string address, Action<IServiceCollection> sdk, Action<ProviderOptions>? options = null, IBilledSendLedger? ledger = null,
        Action<IHttpClientBuilder>? client = null)
        where TClient : class
    {
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<IBilledSendLedger>(ledger ?? new Ledger(_transport));
        services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        sdk(services);
        var builder = services.AddLeveeProvider<TClient>(http => http.BaseAddress = new Uri(address), o =>
        {
            o.RetryDelay = TimeSpan.Zero;
            options?.Invoke(o);
        }).ConfigurePrimaryHttpMessageHandler(() => _transport);
        client?.Invoke(builder);
        return services.BuildServiceProvider();
    }

    /// <param name="retries">AWS's own retries: its default (three attempts) unless set.</param>
    private S3Api S3(Action<ProviderOptions>? options = null, int? retries = null, bool pathStyle = true, Ledger? ledger = null) =>
        Sdk<S3Api>("https://s3.vendor.test/", s => s.AddSingleton<IAmazonS3>(p =>
        {
            var config = new AmazonS3Config
            {
                ServiceURL = "https://s3.vendor.test",
                ForcePathStyle = pathStyle,
                AuthenticationRegion = "us-east-1",
                HttpClientFactory = new S3Transport(p.GetRequiredService<ProviderClient<S3Api>>()),
            };
            if (retries is { } set)
            {
                config.MaxErrorRetry = set;
            }
            return new AmazonS3Client(new BasicAWSCredentials("AKIDEXAMPLE", "secret"), config);
        }), options, ledger).GetRequiredService<S3Api>();

    private PayApi Pay(bool retries = false, Action<ProviderOptions>? options = null, Ledger? ledger = null) =>
        Sdk<PayApi>("https://pay.vendor.test/v1/", s => s.AddSingleton(p => new PaySdk(p.GetRequiredService<ProviderClient<PayApi>>().Transport(), retries)), options, ledger)
            .GetRequiredService<PayApi>();

    private static HttpResponseMessage Empty(HttpStatusCode status) => new(status) { Content = new ByteArrayContent([]) };

    [Fact]
    public async Task An_sdk_call_in_its_action_is_sent_as_it_and_sent_again_after_a_503_with_the_bytes_and_signature_the_sdk_made()
    {
        using var traced = Traced.Start();
        var auth = new ConcurrentQueue<string?>();
        _transport.Then((r, _) =>
        {
            auth.Enqueue(r.Headers.NonValidated.TryGetValues("Authorization", out var signed) ? signed.ToString() : null);
            return Task.FromResult(Empty(HttpStatusCode.ServiceUnavailable));
        }).Then((r, _) =>
        {
            auth.Enqueue(r.Headers.NonValidated.TryGetValues("Authorization", out var signed) ? signed.ToString() : null);
            return Task.FromResult(Empty(HttpStatusCode.OK));
        });

        var put = await Charging(() => S3(retries: 0).PutAsync("k", Ct));

        Assert.True(put.IsSuccess, put.IsSuccess ? null : put.Error.Message);
        Assert.Equal(HttpStatusCode.OK, put.Value.HttpStatusCode);
        Assert.Equal(2, _transport.Sent.Count);
        Assert.Single(_transport.Sent.Select(s => s.Body).Distinct());
        Assert.StartsWith("AWS4-HMAC-SHA256", Assert.Single(auth.Distinct()), StringComparison.Ordinal);
        Assert.All(_transport.Sent, s => Assert.Equal("https://s3.vendor.test/bucket/k?x-id=PutObject", s.Uri.AbsoluteUri));
        var span = Assert.Single(traced.Spans, s => s.DisplayName == "aws_s3 objects.put");
        Assert.Equal(2, span.GetTagItem("levee.provider.attempts"));
    }

    [Fact]
    public async Task An_sdk_is_handed_the_trailers_its_answer_ends_with()
    {
        _transport.Then((_, _) =>
        {
            var answered = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            answered.TrailingHeaders.TryAddWithoutValidation("X-Checksum", "sha256=abc");
            return Task.FromResult(answered);
        });
        var services = Sdk<PayApi>("https://pay.vendor.test/v1/", s => s.AddSingleton(p => new PaySdk(p.GetRequiredService<ProviderClient<PayApi>>().Transport())));

        var checksum = await services.GetRequiredService<PayApi>().ChecksumAsync(new BalanceSdk(services.GetRequiredService<ProviderClient<PayApi>>().Transport()), Ct);

        Assert.Equal("sha256=abc", checksum.Value);
    }

    [Fact]
    public async Task What_levee_answers_is_the_actions_answer_and_the_sdks_own_retries_never_reach_the_vendor()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable);
        var unavailable = await Charging(() => S3().PutAsync("k", Ct));
        var sent = _transport.Sent.Count;
        _transport.Then(HttpStatusCode.TooManyRequests, with: r => r.Headers.RetryAfter = new(TimeSpan.FromSeconds(30)));
        var limited = await Charging(() => S3().PutAsync("k", Ct));

        Assert.Equal(LeveeErrors.ProviderUnavailable, unavailable.Error?.Code);
        Assert.Equal(1 + new ProviderOptions().Retries, sent);
        Assert.Equal(LeveeErrors.ProviderRateLimited, limited.Error?.Code);
        Assert.Equal(TimeSpan.FromSeconds(30), limited.Error?.RetryAfter);
        Assert.Equal(sent + 1, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_head_answers_the_objects_length_past_the_cap_a_404_is_the_sdks_to_read_and_a_body_past_the_cap_is_unexpected()
    {
        _transport.Then((_, _) =>
        {
            var found = Empty(HttpStatusCode.OK);
            found.Content.Headers.ContentLength = 10_000_000;
            found.Headers.ETag = new("\"e1\"");
            return Task.FromResult(found);
        }).Then(HttpStatusCode.NotFound).Then(HttpStatusCode.OK, new string('x', 2048));
        var s3 = S3(o => o.MaxAnswerBytes = 1024);

        var found = await s3.HeadAsync("k", Ct);
        var missing = await s3.HeadAsync("gone", Ct);
        var large = await s3.GetAsync("big", Ct);

        Assert.True(found.IsSuccess, found.IsSuccess ? null : found.Error.Message);
        Assert.Equal((10_000_000L, "\"e1\""), (found.Value!.ContentLength, found.Value.ETag));
        Assert.True(missing.IsSuccess);
        Assert.Null(missing.Value);
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, large.Error?.Code);
    }

    [Fact]
    public async Task A_401_is_the_credential_refused_and_a_redirect_is_unexpected_never_followed()
    {
        _transport.Then(HttpStatusCode.Unauthorized).Then(HttpStatusCode.Redirect, with: r => r.Headers.Location = new Uri("https://elsewhere.test/"));
        var s3 = S3();

        var refused = await s3.HeadAsync("k", Ct);
        var redirected = await s3.HeadAsync("k", Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, refused.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, redirected.Error?.Code);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task An_sdk_request_outside_its_clients_actions_is_never_sent_nor_its_body_read()
    {
        var s3 = S3();
        var undeclared = new SdkCall(Services().GetRequiredService<ProviderRegistration>(), new ProviderAction("other", Acts.Reads, null, false), null,
            (_, _, _) => throw new InvalidOperationException("sent"), null, Ct);

        var put = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => s3.UndeclaredPutAsync(Ct)));
        var head = await Assert.ThrowsAsync<InvalidOperationException>(() => s3.UndeclaredHeadAsync(Ct));
        InvalidOperationException another;
        using (undeclared.Enter())
        {
            another = await Assert.ThrowsAsync<InvalidOperationException>(() => s3.UndeclaredHeadAsync(Ct));
        }
        var unread = await Assert.ThrowsAsync<InvalidOperationException>(() => new PaySdk(PayClient().Transport())
            .ChargeAsync("k", Ct, new Unreadable()));

        Assert.StartsWith("aws_s3's SDK sent a PUT request outside any of its typed client's actions", put.Message, StringComparison.Ordinal);
        Assert.StartsWith("aws_s3's SDK sent a HEAD request outside any of its typed client's actions", head.Message, StringComparison.Ordinal);
        Assert.StartsWith("aws_s3's SDK sent a HEAD request outside", another.Message, StringComparison.Ordinal);
        Assert.StartsWith("pay's SDK sent a POST request outside", unread.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task An_sdk_call_left_running_past_its_action_finds_it_closed_and_a_second_request_in_one_call_is_never_sent()
    {
        _transport.Then((_, _) => Task.FromResult(Empty(HttpStatusCode.OK)));
        var s3 = S3();
        var gate = new TaskCompletionSource();

        var later = await s3.HeadLaterAsync(gate.Task, Ct);
        gate.SetResult();
        var closed = await Assert.ThrowsAsync<InvalidOperationException>(() => later.Value);
        var twice = await Assert.ThrowsAsync<InvalidOperationException>(() => s3.HeadTwiceAsync(Ct));

        Assert.StartsWith("aws_s3's SDK sent a HEAD request outside", closed.Message, StringComparison.Ordinal);
        Assert.StartsWith("aws_s3 objects.head.twice's SDK sent a second request in one call of the action", twice.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task An_sdk_request_off_its_providers_origin_an_act_outside_an_external_operation_and_one_done_once_are_never_sent()
    {
        var hosted = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => S3(pathStyle: false).PutAsync("k", Ct)));
        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() => S3().PutAsync("k", Ct));
        var once = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => S3().PutOnceAsync(Ct)));

        Assert.Contains("https://bucket.s3.vendor.test, away from its provider's origin", hosted.Message, StringComparison.Ordinal);
        Assert.StartsWith("aws_s3 objects.put changes the vendor's state (Acts.Idempotently), and is sent outside any operation's handler", outside.Message, StringComparison.Ordinal);
        Assert.StartsWith("aws_s3 objects.once acts once (Acts.Once), and its SDK call was made without the read that says whether an earlier send of its key landed", once.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task An_sdk_call_its_caller_stops_waiting_on_is_thrown()
    {
        _transport.Hangs();
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Charging(() => S3().PutAsync("k", stop.Token)));
    }

    [Fact]
    public async Task A_keyed_sdk_call_carries_the_apps_key_on_every_attempt_and_one_the_sdk_made_or_none_is_never_sent()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, PayCharged);
        var pay = Pay();

        var charged = await Charging(() => pay.ChargeAsync("send-1", Ct));
        var sdkMade = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => pay.SdkKeyedAsync("send-2", Ct)));
        var sendIdMade = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => pay.SendIdKeyedAsync("send-3", Ct)));
        var keyless = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => pay.KeylessAsync(Ct)));

        Assert.Equal("ch_1", charged.Value);
        Assert.Equal([KeyIn("acme", "send-1"), KeyIn("acme", "send-1")], _transport.Sent.Select(s => s.Key));
        Assert.All([sdkMade, sendIdMade], e => Assert.StartsWith("pay charges.", e.Message, StringComparison.Ordinal));
        Assert.All([sdkMade, sendIdMade], e => Assert.Contains("is held to its key, and the request its vendor's SDK built carries another in", e.Message, StringComparison.Ordinal));
        Assert.StartsWith("pay charges.keyless is held to its key, and its SDK call was sent with none", keyless.Message, StringComparison.Ordinal);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task Keyed_sdk_calls_made_side_by_side_each_carry_their_own_key()
    {
        _transport.Then(async (_, ct) =>
        {
            await Task.Delay(20, ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(PayCharged, Encoding.UTF8, "application/json") };
        });
        var pay = Pay();

        var charged = await Charging(() => Task.WhenAll(Enumerable.Range(0, 8).Select(i => pay.ChargeAsync($"send-{i}", Ct))));

        Assert.All(charged, c => Assert.True(c.IsSuccess));
        Assert.Equal(Enumerable.Range(0, 8).Select(i => KeyIn("acme", $"send-{i}")).Order(), _transport.Sent.Select(s => s.Key!).Order());
    }

    [Fact]
    public async Task Two_scopes_sdk_calls_with_an_equal_send_id_carry_two_keys()
    {
        _transport.Then(HttpStatusCode.OK, PayCharged).Then(HttpStatusCode.OK, PayCharged);
        var pay = Pay();

        await In("acme", () => pay.ChargeAsync("send-1", Ct));
        await In("globex", () => pay.ChargeAsync("send-1", Ct));

        Assert.Equal([KeyIn("acme", "send-1"), KeyIn("globex", "send-1")], _transport.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task An_sdks_own_retry_after_a_4xx_or_after_levees_failure_never_reaches_the_vendor()
    {
        _transport.Then(HttpStatusCode.Conflict);
        var afterRefusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Pay(retries: true).ReadAsync(null, Ct));
        _transport.Then(HttpStatusCode.ServiceUnavailable);
        var afterFailure = await Pay(retries: true, options: o => o.Retries = 0).ReadAsync(null, Ct);

        Assert.StartsWith("pay charges.read's SDK sent a second request in one call of the action", afterRefusal.Message, StringComparison.Ordinal);
        Assert.Equal(LeveeErrors.ProviderUnavailable, afterFailure.Error?.Code);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task An_sdk_upload_that_stalls_is_the_calls_failure_and_one_read_past_its_actions_end_is_never_sent()
    {
        _transport.Then(HttpStatusCode.OK, PayCharged);
        var stalled = await Pay(options: o => (o.TotalTimeout, o.AttemptTimeout) = (TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200))).ReadAsync(new HeldUpload(new TaskCompletionSource().Task), Ct);
        var gate = new TaskCompletionSource();
        var later = await Pay().ReadLaterAsync(new HeldUpload(gate.Task), Ct);
        gate.SetResult();
        var closed = await Assert.ThrowsAsync<InvalidOperationException>(() => later.Value);

        Assert.Equal(LeveeErrors.ProviderUnavailable, stalled.Error?.Code);
        Assert.StartsWith("pay's SDK sent a POST request outside", closed.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task An_sdk_calls_upload_and_its_send_are_held_to_one_deadline()
    {
        _transport.Then(async (_, ct) =>
        {
            await Task.Delay(400, ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(PayCharged, Encoding.UTF8, "application/json") };
        });

        var late = await Pay(options: o => (o.TotalTimeout, o.AttemptTimeout) = (TimeSpan.FromMilliseconds(600), TimeSpan.FromMilliseconds(600)))
            .ReadAsync(new HeldUpload(Task.Delay(400, Ct)), Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, late.Error?.Code);
    }

    [Fact]
    public async Task Two_requests_in_one_call_send_one_and_an_action_called_in_another_sends_as_its_own()
    {
        _transport.Then(async (_, ct) =>
        {
            await Task.Delay(50, ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(PayCharged, Encoding.UTF8, "application/json") };
        });
        var pay = Pay();

        var both = await Assert.ThrowsAsync<InvalidOperationException>(() => pay.ReadBothAsync(Ct));
        using var traced = Traced.Start();
        var nested = await pay.ReadNestedAsync(Ct);

        Assert.StartsWith("pay charges.read.both's SDK sent a second request in one call of the action", both.Message, StringComparison.Ordinal);
        Assert.True(nested.IsSuccess, nested.IsSuccess ? null : nested.Error.Message);
        Assert.Equal(["pay charges.read", "pay charges.read.nested"], traced.Spans.Select(s => s.DisplayName).Order());
        Assert.Equal(3, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_billed_sdk_call_is_recorded_once_its_403_as_the_vendor_answered_and_another_registrations_transport_isnt_its()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.Forbidden);
        var denied = await Pay(ledger: ledger).FindAsync(Ct);
        // The action's client and the SDK's transport, each of its own service provider's registration.
        var other = new PayApi(PayClient(), new PaySdk(PayClient().Transport()));

        var elsewhere = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => other.ChargeAsync("send-1", Ct)));

        Assert.Equal("pay.denied", denied.Error?.Code);
        Assert.Equal("pay charges.find", $"{ledger.Started.Single().Send.Provider} {ledger.Started.Single().Send.Action}");
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 403, null, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
        Assert.StartsWith("pay's SDK sent a POST request outside any of its typed client's actions", elsewhere.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    /// <summary>A client of a service provider of its own, so of a registration of its own.</summary>
    private ProviderClient<PayApi> PayClient() =>
        Sdk<PayApi>("https://pay.vendor.test/v1/", s => s.AddSingleton(new PaySdk(new HttpClient()))).GetRequiredService<ProviderClient<PayApi>>();
}
