using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Levee.Cli;

/// <summary>
/// The one connection the collector sends a Host what the Host proved itself for (the playground's call, a webhook's replay):
/// the hello and what follows ride the socket the hello proved, and a second socket is refused, so a process that takes the
/// Host's port after the hello never receives it; what's written on it tells a request that never left from one the Host may
/// have acted on.
/// </summary>
internal sealed class DevHostConnection
{
    private long _written;
    private int _opened;

    /// <summary>What a hello's answer is read to: its proof is a line, so anything longer isn't one.</summary>
    public const int MaxHello = 4096;

    public long Written => Interlocked.Read(ref _written);

    /// <summary>
    /// At most <paramref name="cap"/> bytes of an answer read with its headers alone, as they come: a length the sender claims
    /// is never trusted, and what follows the cap is never read.
    /// </summary>
    public static async Task<(string Text, bool Truncated)> ReadAsync(HttpContent content, int cap, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[cap + 1];
        var read = 0;
        int n;
        while (read < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(read), ct)) > 0)
        {
            read += n;
        }
        return (Encoding.UTF8.GetString(buffer, 0, Math.Min(read, cap)), read > cap);
    }

    /// <summary>The Host's URL is dev's own, on this machine's loopback: nothing is sent anywhere else.</summary>
    public static bool Loopback(Uri at) =>
        string.Equals(at.Host, "localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(at.Host, out var address) && IPAddress.IsLoopback(address));

    /// <summary>A request pinned to HTTP/1.1, so it can't move to a connection of another protocol's.</summary>
    public static HttpRequestMessage Request(HttpMethod method, Uri uri) =>
        new(method, uri) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };

    public HttpMessageHandler Handler(TimeSpan idle) => new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false,
        MaxConnectionsPerServer = 1,
        ConnectTimeout = TimeSpan.FromSeconds(2),
        PooledConnectionLifetime = Timeout.InfiniteTimeSpan,
        PooledConnectionIdleTimeout = idle,
        ConnectCallback = async (context, ct) =>
        {
            if (Interlocked.Increment(ref _opened) > 1)
            {
                throw new IOException("The proven connection closed; no other is opened.");
            }
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(context.DnsEndPoint, ct);
                return new Counted(new NetworkStream(socket, ownsSocket: true), this);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    private sealed class Counted(Stream inner, DevHostConnection connection) : Stream
    {
        public override bool CanRead => inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => inner.CanWrite;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => inner.Read(buffer);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Interlocked.Add(ref connection._written, count);
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Interlocked.Add(ref connection._written, buffer.Length);
            inner.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Interlocked.Add(ref connection._written, count);
            return inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Add(ref connection._written, buffer.Length);
            return inner.WriteAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
