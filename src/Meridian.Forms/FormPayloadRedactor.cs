using System.Text.Json;
using Meridian.Abstractions.Activities;

namespace Meridian.Forms;

/// <summary>
/// Produces a read-safe copy of a stored submission by enforcing
/// <c>x-read-roles</c> metadata. The stored <see cref="JsonElement"/> is never
/// mutated.
/// </summary>
public sealed class FormPayloadRedactor
{
    public const string RedactedSentinel = "[REDACTED]";

    private const string ReadRolesExtension = "x-read-roles";

    public JsonElement Redact(
        FormDefinition form,
        JsonElement storedPayload,
        ActorContext actor,
        RedactionMode? modeOverride = null)
    {
        ArgumentNullException.ThrowIfNull(form);
        return Redact(storedPayload, form.JsonSchema, actor, modeOverride);
    }

    public JsonElement Redact(
        JsonElement storedPayload,
        JsonElement jsonSchema,
        ActorContext actor,
        RedactionMode? modeOverride = null)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var navigator = new FormSchemaNavigator(jsonSchema);
        var actorRoles = new HashSet<string>(
            actor.Roles ?? Array.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);

        return FormJsonWriting.WriteToElement(writer =>
            WriteRedactedElement(
                writer,
                storedPayload,
                jsonSchema,
                navigator,
                actorRoles,
                modeOverride));
    }

    public JsonElement Redact(
        JsonElement storedPayload,
        FormDefinition form,
        ActorContext actor,
        RedactionMode? modeOverride = null) =>
        Redact(form, storedPayload, actor, modeOverride);

    public JsonElement Redact(
        JsonElement storedPayload,
        ActorContext actor,
        JsonElement jsonSchema,
        RedactionMode? modeOverride = null) =>
        Redact(storedPayload, jsonSchema, actor, modeOverride);

    public JsonElement RedactForRead(
        JsonElement storedPayload,
        JsonElement jsonSchema,
        ActorContext actor,
        RedactionMode? modeOverride = null) =>
        Redact(storedPayload, jsonSchema, actor, modeOverride);

    public JsonElement RedactForRead(
        FormDefinition form,
        JsonElement storedPayload,
        ActorContext actor,
        RedactionMode? modeOverride = null) =>
        Redact(storedPayload, form.JsonSchema, actor, modeOverride);

    public JsonElement RedactForRead(
        JsonElement storedPayload,
        FormDefinition form,
        ActorContext actor,
        RedactionMode? modeOverride = null) =>
        Redact(form, storedPayload, actor, modeOverride);

    private static void WriteRedactedElement(
        Utf8JsonWriter writer,
        JsonElement value,
        JsonElement schema,
        FormSchemaNavigator navigator,
        IReadOnlyCollection<string> actorRoles,
        RedactionMode? modeOverride)
    {
        if (value.ValueKind == JsonValueKind.Object &&
            navigator.TryGetProperties(
                schema,
                out var declaredProperties))
        {
            writer.WriteStartObject();

            foreach (var property in value.EnumerateObject())
            {
                if (!declaredProperties.TryGetValue(
                        property.Name,
                        out var propertySchema))
                {
                    // The redactor is not an anti-mass-assignment control;
                    // undeclared data is preserved verbatim.
                    writer.WritePropertyName(property.Name);
                    property.Value.WriteTo(writer);
                    continue;
                }

                var allowed = navigator.IsAllowed(
                    propertySchema,
                    ReadRolesExtension,
                    actorRoles);

                if (!allowed)
                {
                    var omit = modeOverride == RedactionMode.Omit ||
                               navigator.IsOmitRequested(propertySchema);
                    if (omit)
                    {
                        continue;
                    }

                    writer.WritePropertyName(property.Name);
                    writer.WriteStringValue(RedactedSentinel);
                    continue;
                }

                writer.WritePropertyName(property.Name);
                WriteRedactedElement(
                    writer,
                    property.Value,
                    propertySchema,
                    navigator,
                    actorRoles,
                    modeOverride);
            }

            writer.WriteEndObject();
            return;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();

            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                if (navigator.TryGetItemSchema(
                        schema,
                        index,
                        out var itemSchema))
                {
                    WriteRedactedElement(
                        writer,
                        item,
                        itemSchema,
                        navigator,
                        actorRoles,
                        modeOverride);
                }
                else
                {
                    item.WriteTo(writer);
                }

                index++;
            }

            writer.WriteEndArray();
            return;
        }

        value.WriteTo(writer);
    }
}