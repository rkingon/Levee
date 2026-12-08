using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

public static class LeveeConventionsExtensions
{
    /// <summary>
    /// Levee's conventions for the app's context, from its <c>ConfigureConventions</c>: every aggregate root's version is
    /// Postgres's <c>xmin</c>, a concurrency token, so two operations changing one aggregate at once can't both commit; every
    /// child row a root holds loads with it; every <see cref="Sealed{TCredential}"/> is a <c>bytea</c> of ciphertext; a
    /// <see cref="TenantEndpoint"/> is <c>text</c>, its origin and its sealed path; and an <see cref="OAuthGrant"/> is the
    /// <c>uuid</c> its tokens are kept under. A
    /// root that declares <c>uint Version { get; private set; }</c> reads its version there; otherwise it's a shadow
    /// property. In the context itself, so every model of it (the host's, a Tool's, a migration's) is the same.
    /// </summary>
    public static ModelConfigurationBuilder AddLeveeConventions(this ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Conventions.Add(_ => new AggregateVersionConvention());
        configurationBuilder.Properties(typeof(Sealed<>)).HaveColumnType("bytea");
        configurationBuilder.Properties<TenantEndpoint>().HaveColumnType("text").HaveConversion<TenantEndpointConverter, TenantEndpointComparer>();
        configurationBuilder.Properties<OAuthGrant>().HaveColumnType("uuid").HaveConversion<OAuthGrantConverter, OAuthGrantComparer>();
        configurationBuilder.Conventions.Add(_ => new SealedConvention());
        return configurationBuilder;
    }
}
