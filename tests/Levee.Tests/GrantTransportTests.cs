using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Levee.Http;

namespace Levee.Tests;

/// <summary>
/// A token endpoint over loopback: each request's head and whole body read and kept with the connection it came on; the first
/// connection's first request answered, every later one dropped unanswered, or answered with a Basic challenge.
/// </summary>
internal sealed class FormServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly bool _challenge;
    private int _connections;
    private int _requests;

    public FormServer(bool challenge = false)
    {
        _challenge = challenge;
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/oauth/token");

    public ConcurrentQueue<(int Connection, string Form)> Forms { get; } = new();

    /// <summary>Each request's target as its request line carried it.</summary>
    public ConcurrentQueue<string> Targets { get; } = new();

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            _ = ServeAsync(client, Interlocked.Increment(ref _connections));
        }
    }

    private async Task ServeAsync(TcpClient client, int connection)
    {
        using (client)
        {
            var stream = client.GetStream();
            while (await ReadAsync(stream) is var (target, form) && form is not null)
            {
                Targets.Enqueue(target);
                Forms.Enqueue((connection, form));
                var first = Interlocked.Increment(ref _requests) == 1;
                if (!first && !_challenge)
                {
                    client.Client.Close();
                    return;
                }
                var (status, extra, body) = first ? ("200 OK", "", """{"access_token":"a","token_type":"bearer"}""") : ("401 Unauthorized", "WWW-Authenticate: Basic realm=\"t\"\r\n", "{}");
                var bytes = Encoding.UTF8.GetBytes(body);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{extra}Content-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: keep-alive\r\n\r\n"));
                await stream.WriteAsync(bytes);
            }
        }
    }

    private static async Task<(string Target, string? Form)> ReadAsync(NetworkStream stream)
    {
        var head = new StringBuilder();
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(one) == 0)
            {
                return ("", null);
            }
            head.Append((char)one[0]);
        }
        var length = head.ToString().Split("\r\n").Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(p => int.Parse(p[1].Trim(), System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
        var body = new byte[length];
        await stream.ReadExactlyAsync(body);
        return (head.ToString().Split(' ', 3)[1], Encoding.UTF8.GetString(body));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        _stop.Dispose();
    }
}

/// <summary>
/// An https stand-in over loopback, its certificate issued by a development CA of its own that no machine trusts: every
/// request answered 200 on the connection it came on.
/// </summary>
internal sealed class StandInServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;

    public StandInServer()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Levee development CA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, false, 0, critical: true));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        // Loaded again with its key, as SslStream serves only a certificate whose key the platform holds.
        Certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public X509Certificate2 Certificate { get; }

    public Uri Address => new($"https://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/oauth/token");

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        await using (var tls = new SslStream(client.GetStream()))
        {
            try
            {
                await tls.AuthenticateAsServerAsync(Certificate);
                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await tls.ReadAsync(one) > 0)
                {
                    head.Append((char)one[0]);
                }
                await tls.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            }
            catch (Exception failed) when (failed is IOException or System.Security.Authentication.AuthenticationException)
            {
                // The client refused the handshake: what's under test, answered on the client's side.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        _stop.Dispose();
        Certificate.Dispose();
    }
}

/// <summary>Levee's own transport for a token endpoint: no connection reused, no challenge answered, so a form is written once.</summary>
public sealed class GrantTransportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpRequestMessage Form(Uri address, string refresh) =>
        new(HttpMethod.Post, address) { Content = new FormUrlEncodedContent([new("grant_type", "refresh_token"), new("refresh_token", refresh)]) };

    [Fact]
    public async Task Each_exchange_goes_on_a_connection_of_its_own_and_one_dropped_unanswered_is_written_once()
    {
        await using var server = new FormServer();
        using var http = new HttpClient(GrantTransport.Make());

        using var warm = await http.SendAsync(Form(server.Address, "r-0"), Ct);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.SendAsync(Form(server.Address, "r-1"), Ct));

        Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        Assert.Equal([(1, "grant_type=refresh_token&refresh_token=r-0"), (2, "grant_type=refresh_token&refresh_token=r-1")], server.Forms);
    }

    [Fact]
    public async Task A_token_endpoints_path_and_query_reach_the_wire_as_written()
    {
        await using var server = new FormServer();
        using var http = new HttpClient(GrantTransport.Make());
        const string written = "/oauth/./v2/..//t%6Fken?tenant=a%2Fb&tenant=%7E";

        using var sent = await http.SendAsync(Form(TokenEndpointPath.At(server.Address, written), "r-0"), Ct);

        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(written, Assert.Single(server.Targets));
    }

    [Fact]
    public async Task A_challenge_is_answered_to_the_caller_never_by_sending_the_form_again()
    {
        await using var server = new FormServer(challenge: true);
        using var http = new HttpClient(GrantTransport.Make());

        using var warm = await http.SendAsync(Form(server.Address, "r-0"), Ct);
        using var challenged = await http.SendAsync(Form(server.Address, "r-1"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, challenged.StatusCode);
        Assert.Single(server.Forms, f => f.Form.EndsWith("r-1", StringComparison.Ordinal));
    }

    /// <summary>
    /// A token endpoint is reached by Levee's transport, never the provider's handler, so a stand-in's development CA that
    /// only that handler trusts doesn't reach it: the machine's roots decide, so its CA must be one the machine trusts.
    /// </summary>
    [Fact]
    public async Task A_stand_ins_development_ca_trusted_by_the_providers_handler_alone_never_reaches_the_token_endpoint()
    {
        await using var server = new StandInServer();
        var grant = Assert.IsType<SocketsHttpHandler>(GrantTransport.Make());
        using var http = new HttpClient(grant);
        using var trusting = new HttpClient(new SocketsHttpHandler
        {
            SslOptions =
            {
                CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    CustomTrustStore = { server.Certificate },
                    RevocationMode = X509RevocationMode.NoCheck,
                },
            },
        });

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => http.SendAsync(Form(server.Address, "r-0"), Ct));
        using var reached = await trusting.SendAsync(Form(server.Address, "r-0"), Ct);

        Assert.Equal(HttpRequestError.SecureConnectionError, refused.HttpRequestError);
        Assert.True(GrantTransport.NeverConnected(refused));
        Assert.Equal(HttpStatusCode.OK, reached.StatusCode);
        Assert.Null(grant.SslOptions.CertificateChainPolicy);
        Assert.Null(grant.SslOptions.RemoteCertificateValidationCallback);
    }
}
