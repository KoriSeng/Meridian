using System.Text.Json;
using Json.Schema;

namespace Meridian.Forms;

/// <summary>
/// Validates sanitized payloads against a Draft 2020-12 JSON Schema using
/// <c>JsonSchema.Net</c> and projects leaf failures into an RFC 9457-compatible
/// <see cref="FormValidationProblem"/>.
/// </summary>
public sealed class FormValidator
{
    private static readonly EvaluationOptions ValidationEvaluationOptions = new()
    {
        OutputFormat = OutputFormat.List,
        IncludeApplicatorErrors = false
    };

    public FormValidationResult Validate(
        FormDefinition form,
        JsonElement payload)
    {
        ArgumentNullException.ThrowIfNull(form);
        return Validate(payload, form.JsonSchema);
    }

    public FormValidationResult Validate(
        JsonElement payload,
        JsonElement jsonSchema)
    {
        var schema = JsonSchema.Build(
            jsonSchema,
            new BuildOptions { Dialect = Dialect.Draft202012 });

        var evaluation = schema.Evaluate(payload, ValidationEvaluationOptions);
        if (evaluation.IsValid)
        {
            return FormValidationResult.Success;
        }

        var errors = ExtractErrors(evaluation, jsonSchema);
        var errorCount = errors.Values.Sum(static messages => messages.Length);

        var problem = new FormValidationProblem
        {
            Detail = $"The submitted form payload failed validation with {errorCount} error(s).",
            Errors = errors
        };

        return new FormValidationResult(false, problem);
    }

    public FormValidationResult Validate(
        JsonElement payload,
        FormDefinition form) =>
        Validate(form, payload);

    public FormValidationResult ValidatePayload(
        JsonElement payload,
        JsonElement jsonSchema) =>
        Validate(payload, jsonSchema);

    private static Dictionary<string, string[]> ExtractErrors(
        EvaluationResults evaluation,
        JsonElement jsonSchema)
    {
        var collected = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        CollectErrors(evaluation, jsonSchema, collected);

        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (pointer, messages) in collected)
        {
            result[pointer] = messages.ToArray();
        }

        return result;
    }

    private static void CollectErrors(
        EvaluationResults node,
        JsonElement jsonSchema,
        Dictionary<string, List<string>> collected)
    {
        if (node.Errors is { Count: > 0 })
        {
            var rawPointer = ToJsonPointer(node.InstanceLocation.ToString());
            var pointer = FormValidationPathCorrector.Correct(
                rawPointer,
                node.EvaluationPath.ToString(),
                jsonSchema);

            if (!collected.TryGetValue(pointer, out var messages))
            {
                messages = new List<string>();
                collected[pointer] = messages;
            }

            foreach (var error in node.Errors.Values)
            {
                if (!messages.Contains(error, StringComparer.Ordinal))
                {
                    messages.Add(error);
                }
            }
        }

        if (node.Details is null)
        {
            return;
        }

        foreach (var child in node.Details)
        {
            CollectErrors(child, jsonSchema, collected);
        }
    }

    private static string ToJsonPointer(string? pointer)
    {
        if (string.IsNullOrEmpty(pointer))
        {
            return "/";
        }

        return pointer.StartsWith('/') ? pointer : "/" + pointer;
    }
}