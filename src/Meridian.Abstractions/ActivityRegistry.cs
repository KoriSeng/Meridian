using Microsoft.Extensions.DependencyInjection;

namespace Meridian.Abstractions.Activities;

/// <summary>A registered activity key and its concrete implementation type.</summary>
public sealed record ActivityRegistration(string Key, Type ActivityType);

/// <summary>Resolves activity implementations and designer metadata by key.</summary>
public interface IActivityRegistry
{
    IReadOnlyList<ActivityDescriptor> Descriptors { get; }

    IWorkflowActivity Resolve(string activityKey);

    bool TryResolve(string activityKey, out IWorkflowActivity? activity);

    ActivityDescriptor GetDescriptor(string activityKey);

    IWorkflowActivity Get(string activityKey) => Resolve(activityKey);

    IWorkflowActivity GetActivity(string activityKey) => Resolve(activityKey);

    ActivityDescriptor GetByKey(string activityKey) => GetDescriptor(activityKey);

    IReadOnlyList<ActivityDescriptor> GetAll() => Descriptors;

    bool TryGet(string activityKey, out IWorkflowActivity? activity) =>
        TryResolve(activityKey, out activity);
}

public sealed class ActivityRegistry : IActivityRegistry
{
    private readonly IServiceProvider _serviceProvider;
    private readonly Dictionary<string, ActivityRegistration> _registrations;
    private readonly Dictionary<string, ActivityDescriptor> _descriptors;

    public ActivityRegistry(
        IServiceProvider serviceProvider,
        IEnumerable<ActivityRegistration> registrations,
        IEnumerable<ActivityDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentNullException.ThrowIfNull(registrations);
        ArgumentNullException.ThrowIfNull(descriptors);

        _serviceProvider = serviceProvider;
        _registrations = new Dictionary<string, ActivityRegistration>(StringComparer.Ordinal);
        _descriptors = new Dictionary<string, ActivityDescriptor>(StringComparer.Ordinal);

        foreach (var descriptor in descriptors)
        {
            _descriptors[descriptor.Key] = descriptor;
        }

        foreach (var registration in registrations)
        {
            if (!_registrations.TryAdd(registration.Key, registration))
            {
                throw new InvalidOperationException(
                    $"An activity with key '{registration.Key}' is already registered.");
            }
        }

        Descriptors = _descriptors.Values
            .OrderBy(descriptor => descriptor.Key, StringComparer.Ordinal)
            .ToArray();
    }

    public IReadOnlyList<ActivityDescriptor> Descriptors { get; }

    public IWorkflowActivity Resolve(string activityKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activityKey);
        if (!_registrations.TryGetValue(activityKey, out var registration))
        {
            throw new KeyNotFoundException(
                $"No activity is registered with key '{activityKey}'.");
        }

        return (IWorkflowActivity)_serviceProvider.GetRequiredService(
            registration.ActivityType);
    }

    public bool TryResolve(string activityKey, out IWorkflowActivity? activity)
    {
        if (string.IsNullOrWhiteSpace(activityKey) ||
            !_registrations.TryGetValue(activityKey, out var registration))
        {
            activity = null;
            return false;
        }

        activity = (IWorkflowActivity)_serviceProvider.GetRequiredService(
            registration.ActivityType);
        return true;
    }

    public ActivityDescriptor GetDescriptor(string activityKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activityKey);
        return _descriptors.TryGetValue(activityKey, out var descriptor)
            ? descriptor
            : throw new KeyNotFoundException(
                $"No activity descriptor is registered with key '{activityKey}'.");
    }
}