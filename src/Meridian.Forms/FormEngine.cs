using System.Text.Json;
using Meridian.Abstractions.Activities;

namespace Meridian.Forms;

/// <summary>
/// Facade over the dual-schema form engine: sanitize-on-write,
/// validate-on-write, and redact-on-read.
/// </summary>
public sealed class FormEngine
{
    public const string RedactedSentinel = FormPayloadRedactor.RedactedSentinel;

    private readonly FormPayloadSanitizer _sanitizer;
    private readonly FormValidator _validator;
    private readonly FormPayloadRedactor _redactor;

    public FormEngine()
        : this(
            new FormPayloadSanitizer(),
            new FormValidator(),
            new FormPayloadRedactor())
    {
    }

    public FormEngine(
        FormPayloadSanitizer sanitizer,
        FormValidator validator,
        FormPayloadRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(sanitizer);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(redactor);

        _sanitizer = sanitizer;
        _validator = validator;
        _redactor = redactor;
    }

    public FormSubmissionProcessingResult ProcessSubmission(
        FormDefinition form,
        JsonElement submittedPayload,
        ActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(actor);

        var sanitized = _sanitizer.Sanitize(form, submittedPayload, actor);
        var validation = _validator.Validate(form, sanitized.Data);

        return new FormSubmissionProcessingResult(sanitized, validation);
    }

    public JsonElement RedactForRead(
        FormDefinition form,
        JsonElement storedPayload,
        ActorContext actor,
        RedactionMode? modeOverride = null)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(actor);

        return _redactor.Redact(form, storedPayload, actor, modeOverride);
    }

    public SanitizedFormPayload Sanitize(
        FormDefinition form,
        JsonElement submittedPayload,
        ActorContext actor) =>
        _sanitizer.Sanitize(form, submittedPayload, actor);

    public FormValidationResult Validate(
        FormDefinition form,
        JsonElement payload) =>
        _validator.Validate(form, payload);
}