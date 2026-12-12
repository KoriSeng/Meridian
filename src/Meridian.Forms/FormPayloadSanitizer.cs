using System.Text.Json;
using Meridian.Abstractions.Activities;

namespace Meridian.Forms;

/// <summary>
/// Recursive anti-mass-assignment sanitizer. It runs before validation and
/// persistence and removes properties that are not declared by the form's
/// JSON Schema or that the actor is not allowed to write.
/// </summary>
public sealed class FormPayloadSanitizer
{
    private const string WriteRolesExtension = "x-write-roles";

    public SanitizedFormPayload Sanitize(
        FormDefinition form,
        JsonElement submittedPayload,
        ActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(form);
        return Sanitize(submittedPayload, form.JsonSchema, actor);
    }

    public SanitizedFormPayload Sanitize(
        JsonElement submittedPayload,
        JsonElement jsonSchema,
        ActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var navigator = new FormSchemaNavigator(jsonSchema);
        var actorRoles = CreateRoleSet(actor);
        var strippedPaths = new List<string>();

        var sanitized = FormJsonWriting.WriteToElement(writer =>
            WriteSanitizedElement(
                writer,
                submittedPayload,
                jsonSchema,
                navigator,
                actorRoles,
                pointer: string.Empty,
                strippedPaths));

        return new SanitizedFormPayload(sanitized, strippedPaths);
    }

    public SanitizedFormPayload Sanitize(
        JsonElement submittedPayload,
        FormDefinition form,
        ActorContext actor) =>
        Sanitize(form, submittedPayload, actor);

    public SanitizedFormPayload Sanitize(
        JsonElement submittedPayload,
        ActorContext actor,
        JsonElement jsonSchema) =>
        Sanitize(submittedPayload, jsonSchema, actor);

    public SanitizedFormPayload SanitizePayload(
        JsonElement submittedPayload,
        JsonElement jsonSchema,
        ActorContext actor) =>
        Sanitize(submittedPayload, jsonSchema, actor);

    public SanitizedFormPayload SanitizePayload(
        FormDefinition form,
        JsonElement submittedPayload,
        ActorContext actor) =>
        Sanitize(form, submittedPayload, actor);

    private static HashSet<string> CreateRoleSet(ActorContext actor) =>
        new(actor.Roles ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

    private static void WriteSanitizedElement(
        Utf8JsonWriter writer,
        JsonElement value,
        JsonElement schema,
        FormSchemaNavigator navigator,
        IReadOnlyCollection<string> actorRoles,
        string pointer,
        List<string> strippedPaths)
    {
        if (value.ValueKind == JsonValueKind.Object &&
            navigator.TryGetProperties(
                schema,
                out var declaredProperties))
        {
            writer.WriteStartObject();

            foreach (var property in value.EnumerateObject())
            {
                var propertyPointer = FormJsonPointer.Append(pointer, property.Name);

                if (!declaredProperties.TryGetValue(property.Name, out var propertySchema))
                {
                    strippedPaths.Add(propertyPointer);
                    continue;
                }

                if (!navigator.IsAllowed(
                        propertySchema,
                        WriteRolesExtension,
                        actorRoles))
                {
                    strippedPaths.Add(propertyPointer);
                    continue;
                }

                writer.WritePropertyName(property.Name);
                WriteSanitizedElement(
                    writer,
                    property.Value,
                    propertySchema,
                    navigator,
                    actorRoles,
                    propertyPointer,
                    strippedPaths);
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
                var itemPointer = FormJsonPointer.Append(pointer, index);
                if (navigator.TryGetItemSchema(
                        schema,
                        index,
                        out var itemSchema))
                {
                    WriteSanitizedElement(
                        writer,
                        item,
                        itemSchema,
                        navigator,
                        actorRoles,
                        itemPointer,
                        strippedPaths);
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