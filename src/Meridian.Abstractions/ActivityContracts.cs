using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meridian.Abstractions.Activities;

/// <summary>The authenticated actor responsible for a workflow interaction.</summary>
public sealed record ActorContext(
    string Subject,
    IReadOnlyList<string> Roles,
    string? DisplayName = null);

/// <summary>Ambient, deterministic information supplied to an activity invocation.</summary>
public sealed record ActivityContext(
    Guid TenantId,
    ActorContext Actor,
    Guid RunId,
    string NodeId,
    string StepIdempotencyKey,
    int Attempt = 1,
    string? TraceParent = null);

/// <summary>The outcome categories an activity can return to the DAG engine.</summary>
public enum ActivityResultStatus
{
    Succeeded,
    Suspend,
    RetryAfter,
    Fail
}

/// <summary>
/// Discriminated activity result. Use the static factories rather than
/// constructing results directly.
/// </summary>
public sealed class ActivityResult<TOutput>
{
    private ActivityResult(
        ActivityResultStatus status,
        TOutput? output,
        TimeSpan? retryDelay,
        string? message)
    {
        Status = status;
        Output = output;
        RetryDelay = retryDelay;
        Message = message;
    }

    public ActivityResultStatus Status { get; }

    public TOutput? Output { get; }

    public TimeSpan? RetryDelay { get; }

    public string? Message { get; }

    public static ActivityResult<TOutput> Succeeded(TOutput output) =>
        new(ActivityResultStatus.Succeeded, output, null, null);

    public static ActivityResult<TOutput> Suspend(string? reason = null) =>
        new(ActivityResultStatus.Suspend, default, null, reason);

    public static ActivityResult<TOutput> RetryAfter(TimeSpan delay, string? reason = null) =>
        new(ActivityResultStatus.RetryAfter, default, delay, reason);

    public static ActivityResult<TOutput> Fail(string errorMessage) =>
        new(ActivityResultStatus.Fail, default, null, errorMessage);
}

/// <summary>
/// Untyped activity result used by the engine bridge. <see cref="Output"/> is
/// always a detached <see cref="JsonElement"/> when present.
/// </summary>
public sealed record ActivityResult(
    ActivityResultStatus Status,
    JsonElement? Output,
    TimeSpan? RetryDelay,
    string? Message)
{
    public static ActivityResult Succeeded(JsonElement? output) =>
        new(ActivityResultStatus.Succeeded, output, null, null);

    public static ActivityResult Suspend(string? reason = null) =>
        new(ActivityResultStatus.Suspend, null, null, reason);

    public static ActivityResult RetryAfter(TimeSpan delay, string? reason = null) =>
        new(ActivityResultStatus.RetryAfter, null, delay, reason);

    public static ActivityResult Fail(string errorMessage) =>
        new(ActivityResultStatus.Fail, null, null, errorMessage);
}

/// <summary>Untyped engine-facing contract implemented by every activity.</summary>
public interface IWorkflowActivity
{
    Type InputType { get; }

    Type OutputType { get; }

    Task<ActivityResult> ExecuteRawAsync(
        JsonElement input,
        ActivityContext context,
        CancellationToken ct);
}

/// <summary>
/// Base class for strongly typed activities. Input/output JSON is camelCase.
/// </summary>
public abstract class WorkflowActivity<TInput, TOutput> : IWorkflowActivity
{
    public static JsonSerializerOptions SerializerOptions { get; } = CreateSerializerOptions();

    public Type InputType => typeof(TInput);

    public Type OutputType => typeof(TOutput);

    public abstract Task<ActivityResult<TOutput>> ExecuteAsync(
        TInput input,
        ActivityContext context,
        CancellationToken ct);

    /// <summary>
    /// Sealed raw entry point: deserializes camelCase JSON, invokes the typed
    /// activity and serializes the typed output back to JSON.
    /// </summary>
    public async Task<ActivityResult> ExecuteRawAsync(
        JsonElement input,
        ActivityContext context,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        var typedInput = input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? default!
            : input.Deserialize<TInput>(SerializerOptions)!;

        var result = await ExecuteAsync(typedInput, context, ct).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(result);

        return result.Status switch
        {
            ActivityResultStatus.Succeeded => ActivityResult.Succeeded(
                JsonSerializer.SerializeToElement(result.Output, SerializerOptions)),
            ActivityResultStatus.Suspend => ActivityResult.Suspend(result.Message),
            ActivityResultStatus.RetryAfter => ActivityResult.RetryAfter(
                result.RetryDelay ?? TimeSpan.Zero,
                result.Message),
            ActivityResultStatus.Fail => ActivityResult.Fail(
                result.Message ?? "Activity failed."),
            _ => ActivityResult.Fail($"Unsupported activity result status '{result.Status}'.")
        };
    }

    Task<ActivityResult> IWorkflowActivity.ExecuteRawAsync(
        JsonElement input,
        ActivityContext context,
        CancellationToken ct) => ExecuteRawAsync(input, context, ct);

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}