using Examples.Adapters;
using Examples.Application;
using Levee;
using Levee.Generated;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>Development's mail, chosen by Providers:Mail as each environment's settings choose it: the outbox, or the vendor's.</summary>
public sealed class OutboxTests : IDisposable
{
    private readonly DirectoryInfo _outbox = Directory.CreateTempSubdirectory("examples-outbox");
    private readonly Clock _clock = new(new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _outbox.Delete(recursive: true);

    [Fact]
    public async Task The_outbox_writes_each_send_once_and_a_repeat_keeps_the_first()
    {
        await using var services = Services(("Providers:Mail", "outbox"), ("Outbox:Directory", _outbox.FullName));
        var mailer = services.GetRequiredService<IMailer>();

        var first = await mailer.SendAsync(new Mail("acme", "Your code", "123456", To: "ada@example.com"), "sign-in:ada", Ct);
        _clock.Now = _clock.Now.AddMinutes(5);
        var repeat = await mailer.SendAsync(new Mail("acme", "Your code", "654321", To: "ada@example.com"), "sign-in:ada", Ct);
        var other = await mailer.SendAsync(new Mail("acme", "Welcome", "Hello", To: "ada@example.com"), "welcome:ada", Ct);

        Assert.True(first.IsSuccess && repeat.IsSuccess && other.IsSuccess);
        var files = Messages();
        Assert.Equal(2, files.Length);
        Assert.All(files, f => Assert.Equal(".eml", f.Extension));
        Assert.DoesNotContain(files, f => Path.GetRelativePath(_outbox.FullName, f.FullName).Contains("ada", StringComparison.Ordinal));
        var code = files.Select(f => File.ReadAllText(f.FullName)).Single(m => m.Contains("Subject: Your code", StringComparison.Ordinal));
        Assert.Equal("Date: Mon, 02 Mar 2026 09:00:00 GMT\nTo: ada@example.com\nSubject: Your code\n\n123456\n", code);
    }

    [Fact]
    public async Task Two_sends_at_once_with_one_key_write_one_message_its_owners_alone()
    {
        await using var services = Services(("Providers:Mail", "outbox"), ("Outbox:Directory", _outbox.FullName));
        var mailer = services.GetRequiredService<IMailer>();

        var sends = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Task.Run(() => mailer.SendAsync(new Mail("acme", "Your code", $"code {i}", To: "ada@example.com"), "sign-in:ada", Ct), Ct)));

        Assert.All(sends, sent => Assert.True(sent.IsSuccess));
        var file = Assert.Single(Messages());
        Assert.Matches(@"\n\ncode \d\n$", await File.ReadAllTextAsync(file.FullName, Ct));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file.FullName));
        }
    }

    [Fact]
    public async Task A_send_cancelled_as_it_writes_leaves_nothing_for_its_key()
    {
        await using var services = Services(("Providers:Mail", "outbox"), ("Outbox:Directory", _outbox.FullName));
        var mailer = services.GetRequiredService<IMailer>();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => mailer.SendAsync(new Mail("acme", "Your code", "123456"), "sign-in:ada", cancelled.Token));
        var again = await mailer.SendAsync(new Mail("acme", "Your code", "123456"), "sign-in:ada", Ct);

        Assert.True(again.IsSuccess);
        Assert.EndsWith("\n\n123456\n", await File.ReadAllTextAsync(Assert.Single(Messages()).FullName, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_send_failing_as_it_writes_leaves_the_one_beside_it_with_its_key_whole()
    {
        await using var services = Services(("Providers:Mail", "outbox"), ("Outbox:Directory", _outbox.FullName));
        var mailer = services.GetRequiredService<IMailer>();
        using var writing = new ManualResetEventSlim();
        using var fail = new ManualResetEventSlim();
        // The clock is read as the message is written: the first send is held there, then fails.
        _clock.Next = () =>
        {
            writing.Set();
            Assert.True(fail.Wait(TimeSpan.FromSeconds(30), Ct));
            throw new OperationCanceledException();
        };

        var first = Task.Run(() => mailer.SendAsync(new Mail("acme", "Your code", "first"), "sign-in:ada", Ct), Ct);
        Result<Unit> second;
        try
        {
            Assert.True(writing.Wait(TimeSpan.FromSeconds(30), Ct));
            second = await mailer.SendAsync(new Mail("acme", "Your code", "second"), "sign-in:ada", Ct);
        }
        finally
        {
            fail.Set();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.True(second.IsSuccess);
        Assert.EndsWith("\n\nsecond\n", await File.ReadAllTextAsync(Assert.Single(Messages()).FullName, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_message_removed_from_its_directory_is_no_send()
    {
        await using var services = Services(("Providers:Mail", "outbox"), ("Outbox:Directory", _outbox.FullName));
        var mailer = services.GetRequiredService<IMailer>();
        await mailer.SendAsync(new Mail("acme", "Your code", "123456"), "sign-in:ada", Ct);
        File.Delete(Assert.Single(Messages()).FullName);

        var again = await Record.ExceptionAsync(() => mailer.SendAsync(new Mail("acme", "Your code", "123456"), "sign-in:ada", Ct));

        // Sent again, or refused where its directory is in the way: never answered as sent with nothing written.
        if (again is null)
        {
            Assert.EndsWith("\n\n123456\n", await File.ReadAllTextAsync(Assert.Single(Messages()).FullName, Ct), StringComparison.Ordinal);
        }
        else
        {
            Assert.IsAssignableFrom<IOException>(again);
        }
    }

    [Fact]
    public void The_outbox_chosen_without_its_directory_is_refused_naming_it()
    {
        using var services = Services(("Providers:Mail", "outbox"));

        var refused = Assert.Throws<InvalidOperationException>(() => services.GetRequiredService<IMailer>());

        Assert.Contains("Outbox:Directory", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_vendors_mail_takes_no_outbox_setting()
    {
        using var services = Services(("Providers:Mail", "acme"));

        Assert.IsNotType<OutboxMailer>(services.GetRequiredService<IMailer>());
    }

    // Every message the outbox holds, and nothing left half-written beside them.
    private FileInfo[] Messages()
    {
        Assert.DoesNotContain(_outbox.GetDirectories(), d => d.Name.EndsWith(".tmp", StringComparison.Ordinal));
        return _outbox.GetFiles("*", SearchOption.AllDirectories);
    }

    private ServiceProvider Services(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings
            .Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))
            .Append(new("Providers:ShippingRates", "embedded"))).Build();
        var services = new ServiceCollection().AddLogging().AddLeveeOperations(configuration);
        services.AddSingleton<TimeProvider>(_clock);
        return services.BuildServiceProvider();
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private Func<DateTimeOffset>? _next;

        public DateTimeOffset Now { get; set; } = now;

        /// <summary>What the next read alone answers.</summary>
        public Func<DateTimeOffset>? Next { set => _next = value; }

        public override DateTimeOffset GetUtcNow() => Interlocked.Exchange(ref _next, null) is { } next ? next() : Now;
    }
}
