namespace Meridian.Abstractions.Activities;

/// <summary>
/// Declares the stable, designer-facing identity of a workflow activity.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ActivityMetadataAttribute : Attribute
{
    public required string Key { get; init; }

    public required string DisplayName { get; init; }

    public string Category { get; init; } = "General";
}