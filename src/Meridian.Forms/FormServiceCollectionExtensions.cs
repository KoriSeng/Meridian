using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meridian.Forms;

/// <summary>Registers the stateless headless form engine services.</summary>
public static class FormServiceCollectionExtensions
{
    public static IServiceCollection AddMeridianForms(
        this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<FormPayloadSanitizer>();
        services.TryAddSingleton<FormValidator>();
        services.TryAddSingleton<FormPayloadRedactor>();
        services.TryAddSingleton<FormEngine>();

        return services;
    }
}