using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meridian.Abstractions.Activities;

public static class ActivityServiceCollectionExtensions
{
    /// <summary>
    /// Registers a typed activity, its descriptor and its engine-facing
    /// <see cref="IWorkflowActivity"/> contract.
    /// </summary>
    public static IServiceCollection AddMeridianActivity<TActivity>(
        this IServiceCollection services)
        where TActivity : class, IWorkflowActivity
    {
        ArgumentNullException.ThrowIfNull(services);

        var activityType = typeof(TActivity);
        if (activityType.IsAbstract)
        {
            throw new InvalidOperationException(
                $"Activity type '{activityType.FullName}' must be concrete.");
        }

        var metadata = ActivityDescriptor.GetMetadata(activityType);
        ValidateMetadata(metadata, activityType);
        EnsureKeyIsUnique(services, metadata.Key, activityType);

        var descriptor = ActivityDescriptor.Create(
            activityType,
            metadata,
            WorkflowActivity<object, object>.SerializerOptions);

        services.AddTransient<TActivity>();
        services.AddTransient<IWorkflowActivity>(
            provider => provider.GetRequiredService<TActivity>());
        services.AddSingleton(new ActivityRegistration(metadata.Key, activityType));
        services.AddSingleton(descriptor);
        services.TryAddSingleton<IActivityRegistry, ActivityRegistry>();
        return services;
    }

    /// <summary>
    /// Registers a pre-built activity instance. Useful for tests and for
    /// activities whose dependencies are managed by the caller.
    /// </summary>
    public static IServiceCollection AddMeridianActivity(
        this IServiceCollection services,
        IWorkflowActivity instance)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(instance);

        var activityType = instance.GetType();
        var metadata = ActivityDescriptor.GetMetadata(activityType);
        ValidateMetadata(metadata, activityType);
        EnsureKeyIsUnique(services, metadata.Key, activityType);

        var descriptor = ActivityDescriptor.Create(
            activityType,
            metadata,
            WorkflowActivity<object, object>.SerializerOptions);

        services.AddSingleton(activityType, instance);
        services.AddSingleton<IWorkflowActivity>(instance);
        services.AddSingleton(new ActivityRegistration(metadata.Key, activityType));
        services.AddSingleton(descriptor);
        services.TryAddSingleton<IActivityRegistry, ActivityRegistry>();
        return services;
    }

    private static void ValidateMetadata(
        ActivityMetadataAttribute metadata,
        Type activityType)
    {
        if (string.IsNullOrWhiteSpace(metadata.Key))
        {
            throw new InvalidOperationException(
                $"Activity type '{activityType.FullName}' has an empty metadata key.");
        }

        if (string.IsNullOrWhiteSpace(metadata.DisplayName))
        {
            throw new InvalidOperationException(
                $"Activity type '{activityType.FullName}' has an empty display name.");
        }
    }

    private static void EnsureKeyIsUnique(
        IServiceCollection services,
        string key,
        Type activityType)
    {
        var duplicate = services.Any(descriptor =>
            descriptor.ServiceType == typeof(ActivityDescriptor) &&
            descriptor.ImplementationInstance is ActivityDescriptor existing &&
            string.Equals(existing.Key, key, StringComparison.Ordinal));

        if (duplicate)
        {
            throw new InvalidOperationException(
                $"An activity with key '{key}' is already registered " +
                $"(attempted registration: '{activityType.FullName}').");
        }
    }
}