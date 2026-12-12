using Meridian.Abstractions.Activities;
using Meridian.Engine;
using Meridian.Messaging.RabbitMq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meridian.Worker;

public static class WorkerServiceCollectionExtensions
{
    public static IServiceCollection AddMeridianWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<OutboxRelayOptions>()
            .Bind(configuration.GetSection(OutboxRelayOptions.SectionName));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SandboxedExpressionEvaluator>();
        services.TryAddSingleton<IActivityRegistry, ActivityRegistry>();
        services.AddSingleton<WorkflowStepConsumerService>();
        services.AddSingleton<IRabbitMqMessageHandler>(
            provider => provider.GetRequiredService<WorkflowStepConsumerService>());
        services.AddHostedService(
            provider => provider.GetRequiredService<WorkflowStepConsumerService>());
        services.AddHostedService<OutboxRelayService>();

        return services;
    }
}