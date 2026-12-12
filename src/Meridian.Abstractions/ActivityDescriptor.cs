using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

namespace Meridian.Abstractions.Activities;

/// <summary>
/// Startup metadata for an activity, including auto-generated JSON Schemas for
/// the designer.
/// </summary>
public sealed record ActivityDescriptor(
    string Key,
    string DisplayName,
    string Category,
    JsonNode InputSchema,
    JsonNode OutputSchema)
{
    public Type? ActivityType { get; init; }

    public Type? InputType { get; init; }

    public Type? OutputType { get; init; }

    public static ActivityDescriptor Create(
        Type activityType,
        ActivityMetadataAttribute metadata,
        JsonSerializerOptions serializerOptions)
    {
        ArgumentNullException.ThrowIfNull(activityType);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(serializerOptions);

        var (inputType, outputType) = ResolveContractTypes(activityType);
        var exporterOptions = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true
        };

        // JsonSchemaExporter requires a TypeInfoResolver on the options. Copy
        // the caller's options so the caller's instance is never frozen.
        var schemaOptions = new JsonSerializerOptions(serializerOptions);
        schemaOptions.TypeInfoResolver ??= new DefaultJsonTypeInfoResolver();

        var inputSchema = JsonSchemaExporter.GetJsonSchemaAsNode(
            schemaOptions,
            inputType,
            exporterOptions);
        var outputSchema = JsonSchemaExporter.GetJsonSchemaAsNode(
            schemaOptions,
            outputType,
            exporterOptions);

        return new ActivityDescriptor(
            metadata.Key,
            metadata.DisplayName,
            metadata.Category,
            inputSchema,
            outputSchema)
        {
            ActivityType = activityType,
            InputType = inputType,
            OutputType = outputType
        };
    }

    public static (Type InputType, Type OutputType) ResolveContractTypes(Type activityType)
    {
        ArgumentNullException.ThrowIfNull(activityType);

        for (var current = activityType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType &&
                current.GetGenericTypeDefinition() == typeof(WorkflowActivity<,>))
            {
                var arguments = current.GetGenericArguments();
                return (arguments[0], arguments[1]);
            }
        }

        throw new InvalidOperationException(
            $"Activity type '{activityType.FullName}' must derive from " +
            "WorkflowActivity<TInput, TOutput> so its contract can be described.");
    }

    public static ActivityMetadataAttribute GetMetadata(Type activityType)
    {
        ArgumentNullException.ThrowIfNull(activityType);
        return activityType.GetCustomAttribute<ActivityMetadataAttribute>(inherit: false)
            ?? throw new InvalidOperationException(
                $"Activity type '{activityType.FullName}' is missing the required " +
                "[ActivityMetadata] attribute.");
    }
}