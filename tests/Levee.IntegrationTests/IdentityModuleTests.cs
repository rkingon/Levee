using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Sign-in as a module of Levee's own: what every process composing the app gets (staff, where a scheme's secret is sealed), and
/// what only the Host activating its Host side does (the identity login, its checks, a code's capture under dev).
/// </summary>
public sealed class IdentityModuleTests : IDisposable
{
    private readonly string _keys = Directory.CreateTempSubdirectory("levee-identity-module-").FullName;

    public void Dispose() => Directory.Delete(_keys, recursive: true);

    [Fact]
    public void A_worker_composing_the_module_keeps_staff_and_serves_no_sign_in()
    {
        var services = new ServiceCollection();

        new IdentityModule().Register(services, null, new LeveeOptions().Staff());

        Assert.Contains(services, d => d.ServiceType == typeof(IStaff) && d.ImplementationType == typeof(PostgresStaff));
        Assert.True(Assert.Single(services.Select(d => d.ImplementationInstance).OfType<StaffOptions>()).Declared);
        // Nothing that needs the identity login, a certificate or sign-in's options: a worker starts without them.
        Assert.DoesNotContain(services, d => d.IsKeyedService && Equals(d.ServiceKey, IdentitySchema.Login));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(ILeveeStartCheck));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(SignInMethods));
    }

    /// <summary>
    /// A process composing the module through the real root and unit of work answers consents and address holders only where a
    /// Host activates its Host side: a worker refuses both with where they're served; a Host signing people in answers who
    /// holds an address, and still refuses consents without third-party clients (served with them: IdentityHostTests.ThirdParty).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Consents_and_address_holders_are_served_where_a_Host_activates_the_Host_side_and_refused_elsewhere(bool host)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        var services = builder.Services;
        services.AddDbContext<Sample.Adapters.SampleDbContext>(o => o.UseNpgsql("Host=unreached"));
        services.AddLeveeOperations(builder.Configuration);
        services.AddLeveePostgres<Sample.Adapters.SampleDbContext>();
        if (host)
        {
            services.AddLeveeIdentity(Settings(), new HostingEnvironment { EnvironmentName = Environments.Production, ApplicationName = nameof(IdentityModuleTests) },
                o => o.SignIn.Passwords());
        }

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var consents = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IConsents>()
            .RevokeAsync(Guid.CreateVersion7(), TestContext.Current.CancellationToken));
        Assert.Equal(ConsentChecks.Unserved.Format("An operation", "revoke a consent"), consents.Message);
        if (host)
        {
            Assert.Equal(typeof(IdentityAddressHolders), services.Last(d => d.ServiceType == typeof(IAddressHolders)).ImplementationType);
        }
        else
        {
            var holders = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IAddressHolders>()
                .HolderAsync("ada@example.test", TestContext.Current.CancellationToken));
            Assert.Equal(AddressChecks.HoldersUnserved.Format("An operation"), holders.Message);
        }
    }

    /// <summary>
    /// Staff connecting clients of their own arrives in a 0.18.x release: the Host composing either half of it doesn't start,
    /// told what to take out; a Host taking members' clients and marking its resources starts as before.
    /// </summary>
    [Fact]
    public void A_host_taking_staff_connections_through_third_party_clients_does_not_start_until_they_arrive()
    {
        var connections = Assert.Throws<InvalidOperationException>(() => new LeveeIdentityOptions().ThirdPartyClients(t => t.Staff()));
        Assert.Equal(ThirdPartyChecks.StaffConnectionsLater.Format(), connections.Message);

        var access = Assert.Throws<InvalidOperationException>(() => new Conventions().LeveeResource("Ops", "integration").LeveeStaffAccess("levee.directory.read"));
        Assert.Equal(ThirdPartyChecks.StaffAccessLater.Format(), access.Message);

        Assert.NotNull(new LeveeIdentityOptions().ThirdPartyClients(t => t.DynamicRegistration()).ThirdParty);
        Assert.NotEmpty(new Conventions().LeveeResource("Ops", "integration").Added);
    }

    private sealed class Conventions : Microsoft.AspNetCore.Builder.IEndpointConventionBuilder
    {
        public List<Action<Microsoft.AspNetCore.Builder.EndpointBuilder>> Added { get; } = [];

        public void Add(Action<Microsoft.AspNetCore.Builder.EndpointBuilder> convention) => Added.Add(convention);

        public void Finally(Action<Microsoft.AspNetCore.Builder.EndpointBuilder> convention) => Added.Add(convention);
    }

    /// <summary>
    /// A credential's call asking a process that serves no third-party clients for consents is refused as where they're served,
    /// access.not_granted for the whole call, before it's told where consents are: never an exception its handler could keep.
    /// </summary>
    [Fact]
    public async Task A_credentials_call_asking_for_consents_where_none_are_served_is_refused_whole()
    {
        var current = new CurrentOperation();
        var consents = new UnservedConsents(current);
        var context = new OperationContext(new Connector("ada", "tenant-a", "https://client.example/oauth.json", new HashSet<string> { "integration" }),
            OperationDescriptor.Create<OpsConsents, int>("identity.ops_consents", "Staff's consents.", "ops.read", Effects.Read, Idempotency.Safe, platform: true),
            new WorkScope(null, ReadOnly: true), DateTimeOffset.UtcNow);
        current.Context = context;

        var refused = await Assert.ThrowsAsync<OperationFailedException>(() => consents.MineAsync(TestContext.Current.CancellationToken));

        Assert.Equal(LeveeErrors.AccessNotGranted, refused.Error.Code);
        Assert.Equal(ConsentChecks.NotAPerson.Format("identity.ops_consents", "list its consents", nameof(Connector)), refused.Error.Message);
        Assert.Same(refused.Error, context.Refused);
    }

    [Fact]
    public void A_scheme_secrets_column_declared_by_the_Composition_is_opened_by_the_Host_side_alone()
    {
        var services = new ServiceCollection();

        services.AddLeveeSchemeSecrets<SignOnRow, ModuleSignOnSecret>(r => r.Client, c => c.Issuer, c => c.Secret);

        Assert.Single(services.Select(d => d.ImplementationInstance).OfType<SchemeSecretsKept>());
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(SchemeSecretOpener) || d.ServiceType == typeof(ILeveeStartCheck));
    }

    /// <summary>A code's delivery carries a secret for one person, so under dev it's shown to the /codes lookup alone: the Host side declares each.</summary>
    [Fact]
    public async Task The_Host_sides_code_deliveries_are_code_bearing_and_it_refuses_a_Host_not_composing_the_module()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Signing:Path"] = Certificate("signing", X509KeyUsageFlags.DigitalSignature),
            ["Identity:Signing:Password"] = "test",
            ["Identity:Encryption:Path"] = Certificate("encryption", X509KeyUsageFlags.KeyEncipherment),
            ["Identity:Encryption:Password"] = "test",
        }).Build();
        var environment = new HostingEnvironment { EnvironmentName = Environments.Production, ApplicationName = nameof(IdentityModuleTests) };

        services.AddLeveeIdentity(configuration, environment, o => o.SignIn
            .EmailCodes(code => new SendEmailCode(code.Address, code.Code))
            .SmsCodes(code => new SendTextCode(code.Address, code.Code)));

        var codes = new CodeBearingOperations(services.Select(d => d.ImplementationInstance).OfType<CodeBearingOperation>());
        Assert.True(codes.Bears(typeof(SendEmailCode)));
        Assert.True(codes.Bears(typeof(SendTextCode)));
        Assert.Contains(services, d => d.ImplementationInstance is IdentityComposedAtStart);
        using var provider = new ServiceCollection().BuildServiceProvider();
        var problems = await IdentityComposedAtStart.Instance.ProblemsAsync(provider, TestContext.Current.CancellationToken);
        Assert.Contains("reference the Levee.Identity package from the project that declares the app's context", Assert.Single(problems), StringComparison.Ordinal);
    }

    /// <summary>
    /// A Host declaring no scheme's secret (a Composition without AddLeveeSchemeSecrets) still validates as it builds: the opener
    /// the Host side registers asks for the declaration only where there is one, and refuses a confidential scheme's redemption.
    /// </summary>
    [Fact]
    public void The_Host_sides_opener_is_made_without_a_declared_column()
    {
        var services = new ServiceCollection();
        services.AddLeveeIdentity(Settings(), new HostingEnvironment { EnvironmentName = Environments.Production, ApplicationName = nameof(IdentityModuleTests) },
            o => o.SignIn.Passwords());

        var opener = Assert.Single(services, d => d.ServiceType == typeof(SchemeSecretOpener));

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(SchemeSecretsKept));
        Assert.All(opener.ImplementationType!.GetConstructors().Single().GetParameters().Where(p => p.ParameterType == typeof(SchemeSecretsKept)),
            p => Assert.True(p.HasDefaultValue));
    }

    private IConfiguration Settings() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Identity:Signing:Path"] = Certificate("signing", X509KeyUsageFlags.DigitalSignature),
        ["Identity:Signing:Password"] = "test",
        ["Identity:Encryption:Path"] = Certificate("encryption", X509KeyUsageFlags.KeyEncipherment),
        ["Identity:Encryption:Password"] = "test",
    }).Build();

    private string Certificate(string purpose, X509KeyUsageFlags usage)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=Levee test {purpose}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, critical: true));
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var path = Path.Combine(_keys, $"{purpose}-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(path, made.Export(X509ContentType.Pkcs12, "test"));
        return path;
    }

    private sealed class SignOnRow
    {
        public Sealed<ModuleSignOnSecret>? Client { get; set; }
    }
}

[Credential]
internal sealed partial record ModuleSignOnSecret(string Issuer, [property: Secret] string Secret);
