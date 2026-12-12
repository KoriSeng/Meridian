using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meridian.Auth.DevStub;

public static class DevStubServiceCollectionExtensions
{
    /// <summary>
    /// Registers the development issuer. The ephemeral
    /// <see cref="DevStubSigningKeyProvider"/> can be resolved from the
    /// container (or supplied as a pre-registered singleton) to configure JWT
    /// validation without making an HTTP call back into the same process.
    /// </summary>
    public static IServiceCollection AddMeridianAuthDevStub(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new DevStubOptions();
        configuration?.GetSection(DevStubOptions.SectionName).Bind(options);

        services.TryAddSingleton(options);
        services.TryAddSingleton<DevStubSigningKeyProvider>();
        services.TryAddSingleton<DevStubTokenService>();

        return services;
    }
}