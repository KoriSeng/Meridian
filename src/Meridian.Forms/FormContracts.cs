using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meridian.Forms;

/// <summary>
/// Dual-schema form definition. <see cref="JsonSchema"/> is the Draft 2020-12
/// validation schema; <see cref="UiSchema"/> is opaque designer metadata that
/// the form engine never inspects.
/// </summary>
public sealed record FormDefinition(
    string FormKey,
    int Version,
    JsonElement JsonSchema,
    JsonElement UiSchema);

/// <summary>The sanitized form payload plus the JSON Pointers that were removed.</summary>
public sealed record SanitizedFormPayload(
    JsonElement Data,
    IReadOnlyList<string> StrippedPaths);

/// <summary>Controls how a field that fails an <c>x-read-roles</c> check is emitted.</summary>
public enum RedactionMode
{
    Sentinel,
    Omit
}

/// <summary>Result of validating a sanitized form payload.</summary>
public sealed record FormValidationResult(bool IsValid, FormValidationProblem? Problem)
{
    public static FormValidationResult Success { get; } = new(true, null);
}

/// <summary>
/// RFC 9457-compatible validation problem. The <see cref="Errors"/> extension
/// member is keyed by RFC 6901 JSON Pointer paths into the submitted payload.
/// </summary>
public sealed record FormValidationProblem
{
    public const string DefaultType = "https://meridian.dev/problems/form-validation-failed";
    public const string DefaultTitle = "Form validation failed";
    public const int DefaultStatus = 422;

    [JsonPropertyName("type")]
    public string Type { get; init; } = DefaultType;

    [JsonPropertyName("title")]
    public string Title { get; init; } = DefaultTitle;

    [JsonPropertyName("status")]
    public int Status { get; init; } = DefaultStatus;

    [JsonPropertyName("detail")]
    public string Detail { get; init; } = string.Empty;

    [JsonPropertyName("errors")]
    public IReadOnlyDictionary<string, string[]> Errors { get; init; }
        = new Dictionary<string, string[]>(StringComparer.Ordinal);
}

/// <summary>
/// Combined output of sanitizing a submission and then validating the
/// sanitized payload. Sanitization always runs first so undeclared or
/// write-protected fields cannot influence validation or persistence.
/// </summary>
public sealed record FormSubmissionProcessingResult(
    SanitizedFormPayload SanitizedPayload,
    FormValidationResult ValidationResult)
{
    public SanitizedFormPayload Sanitized => SanitizedPayload;

    public FormValidationResult Validation => ValidationResult;

    public bool IsValid => ValidationResult.IsValid;

    public JsonElement Data => SanitizedPayload.Data;

    public IReadOnlyList<string> StrippedPaths => SanitizedPayload.StrippedPaths;

    public FormValidationProblem? Problem => ValidationResult.Problem;
}