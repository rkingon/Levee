using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>A source's Connect that reaches the key ring itself, where a webhook key the connection keeps is Levee's to open (LEVEE126).</summary>
public sealed class InboundConnectTests
{
    // Data Protection's own shape, as ASP.NET Core declares it: a provider of protectors, and an unprotect over text.
    private static readonly Lazy<Task<MetadataReference>> DataProtection = new(async () =>
        (await Probe.CompileAsync(new Probe.Settings(""), """
            namespace Microsoft.AspNetCore.DataProtection;

            public interface IDataProtectionProvider
            {
                IDataProtector CreateProtector(string purpose);
            }

            public interface IDataProtector : IDataProtectionProvider
            {
                byte[] Unprotect(byte[] protectedData);
            }

            public static class DataProtectionCommonExtensions
            {
                public static string Unprotect(this IDataProtector protector, string protectedData) => protectedData;
            }
            """, "Microsoft.AspNetCore.DataProtection")).Reference());

    private const string Shapes = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;
        using Microsoft.AspNetCore.DataProtection;
        using Microsoft.Extensions.DependencyInjection;

        namespace App.Composition;

        public sealed record Hook(string Id);

        public sealed class HookSource : IInboundSource<Hook>
        {
            public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

            public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

            public Task<Result<Unit>> DeliverAsync(Hook record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
        }

        public sealed record Hooks(string Protected, string Secret);

        """;

    private static async Task<Probe.Output> Compile(string code) =>
        await Probe.CompileAsync("Composition", Shapes + code, "App.Composition", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, await DataProtection.Value]);

    private static string Message(Diagnostic d) => d.GetMessage(CultureInfo.InvariantCulture);

    public static TheoryData<string, string> ByHand() => new()
    {
        {
            "o.Connect = (services, connection, ct) => ValueTask.FromResult<InboundConnection?>(new InboundConnection(new SystemPrincipal(\"hooks\"), InboundBinding.Platform(\"hooks\"),\n"
            + "    new InboundMaterial(System.Text.Encoding.UTF8.GetBytes(services.GetRequiredService<IDataProtectionProvider>().CreateProtector(\"hooks\").Unprotect(services.GetRequiredService<Hooks>().Protected)))))",
            "DataProtectionCommonExtensions.Unprotect"
        },
        {
            "o.Connect = Read;\n"
            + "static ValueTask<InboundConnection?> Read(IServiceProvider services, string connection, CancellationToken ct)\n{\n"
            + "    var protector = services.GetRequiredService<IDataProtector>();\n"
            + "    return ValueTask.FromResult<InboundConnection?>(null);\n}",
            "IDataProtector"
        },
    };

    [Theory]
    [InlineData("o.Connect ??= ")]
    [InlineData("o.Connect += ")]
    public async Task A_Connect_set_by_any_assignment_that_reaches_the_key_ring_is_refused(string assignment)
    {
        var output = await Compile("public static class Inbox\n{\n    public static IServiceCollection AddHooks(IServiceCollection services) =>\n"
            + "        services.AddLeveeInbound<HookSource, Hook>(\"hooks\", o =>\n        {\n            " + assignment
            + "(services, connection, ct) => { _ = services.GetRequiredService<IDataProtector>(); return ValueTask.FromResult<InboundConnection?>(null); };\n        });\n}");

        Assert.StartsWith("HookSource's Connect reaches the key ring itself (IDataProtector)", Message(Assert.Single(output.Errors, d => d.Id == "LEVEE126")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Connect_set_in_an_object_initializer_that_reaches_the_key_ring_is_refused()
    {
        var output = await Compile("public static class Inbox\n{\n    public static InboundOptions Options() => new()\n    {\n"
            + "        Connect = (services, connection, ct) => { _ = services.GetRequiredService<IDataProtectionProvider>(); return ValueTask.FromResult<InboundConnection?>(null); },\n    };\n}");

        Assert.StartsWith("<YourSource>'s Connect reaches the key ring itself (IDataProtectionProvider)", Message(Assert.Single(output.Errors, d => d.Id == "LEVEE126")), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ByHand))]
    public async Task A_Connect_that_reaches_the_key_ring_is_refused(string connect, string reached)
    {
        var output = await Compile("public static class Inbox\n{\n    public static IServiceCollection AddHooks(IServiceCollection services) =>\n"
            + "        services.AddLeveeInbound<HookSource, Hook>(\"hooks\", o =>\n        {\n            " + connect + ";\n        });\n}");

        var error = Assert.Single(output.Errors, d => d.Id == "LEVEE126");
        Assert.StartsWith($"HookSource's Connect reaches the key ring itself ({reached})", Message(error), StringComparison.Ordinal);
        Assert.Contains("o.ConnectFrom<<YourRoot>, <YourWebhookKey>>([r => r.<YourKeySlot>], k => k.<YourSecret>)", Message(error), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Connect_reading_its_key_from_settings_isnt_refused()
    {
        var output = await Compile("public static class Inbox\n{\n    public static IServiceCollection AddHooks(IServiceCollection services) =>\n"
            + "        services.AddLeveeInbound<HookSource, Hook>(\"hooks\", o => o.Connect = (services, connection, ct) =>\n"
            + "            ValueTask.FromResult<InboundConnection?>(connection == \"platform\"\n"
            + "                ? new InboundConnection(new SystemPrincipal(\"hooks\"), InboundBinding.Platform(\"hooks\"),\n"
            + "                    new InboundMaterial(System.Text.Encoding.UTF8.GetBytes(services.GetRequiredService<Hooks>().Secret)))\n"
            + "                : null));\n}");

        Assert.DoesNotContain("LEVEE126", output.Ids);
        Assert.DoesNotContain(output.Errors, d => d.Id.StartsWith("CS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_source_connecting_from_its_root_isnt_refused()
    {
        var output = await Compile("""
            [Credential] public sealed partial record HookKey([property: Secret] string Secret);

            public sealed class HookLine : IAggregateRoot
            {
                public Guid Id { get; private set; }

                public Sealed<HookKey>? KeyA { get; private set; }

                public Sealed<HookKey>? KeyB { get; private set; }

                public bool Enabled { get; private set; }
            }

            public static class Inbox
            {
                public static IServiceCollection AddHooks(IServiceCollection services) =>
                    services.AddLeveeInbound<HookSource, Hook>("hooks", o => o.ConnectFrom<HookLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, where: l => l.Enabled));
            }
            """);

        Assert.DoesNotContain("LEVEE126", output.Ids);
        Assert.DoesNotContain(output.Errors, d => d.Id.StartsWith("CS", StringComparison.Ordinal));
    }
}
