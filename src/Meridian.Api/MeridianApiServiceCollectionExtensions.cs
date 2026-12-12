using Meridian.Abstractions.Activities;
using Meridian.Auth.Oidc;
using Meridian.Engine;
using Meridian.Forms;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meridian.Api;

public static class MeridianApiServiceCollectionExtensions
{
    public static IServiceCollection AddMeridianApi(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddHttpContextAccessor();
        services.AddProblemDetails();
        services.AddOpenApi();
        services.AddMeridianForms();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SandboxedExpressionEvaluator>();
        services.TryAddSingleton<IActivityRegistry, ActivityRegistry>();
        services.TryAddSingleton<MeridianApiService>();

        services.AddOpenTelemetry()
            .WithTracing(tracing => tracing
                .AddSource("Meridian.Api")
                .AddSource("Meridian.Worker")
                .AddSource("Meridian.Messaging"));

        return services;
    }
}