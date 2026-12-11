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
        var files = _outbox.GetFiles();
        Assert.Equal(2, files.Length);
        Assert.All(files, f => Assert.Equal(".eml", f.Extension));
        Assert.DoesNotContain(files, f => f.Name.Contains("ada", StringComparison.Ordinal));
        var code = files.Select(f => File.ReadAllText(f.FullName)).Single(m => m.Contains("Subject: Your code", StringComparison.Ordinal));
        Assert.Equal("Date: Mon, 02 Mar 2026 09:00:00 GMT\nTo: ada@example.com\nSubject: Your code\n\n123456\n", code);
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
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
