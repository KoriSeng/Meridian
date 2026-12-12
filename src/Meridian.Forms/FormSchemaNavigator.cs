using System.Globalization;
using System.Text.Json;

namespace Meridian.Forms;

/// <summary>
/// Shared, read-only schema traversal helpers. All schema access is performed
/// against <see cref="JsonElement"/> so neither the stored payload nor the
/// schema document is ever mutated.
/// </summary>
internal sealed class FormSchemaNavigator
{
    private readonly JsonElement _rootSchema;
    private readonly Dictionary<string, JsonElement?> _referenceCache =
        new(StringComparer.Ordinal);

    public FormSchemaNavigator(JsonElement rootSchema)
    {
        _rootSchema = rootSchema;
    }

    /// <summary>
    /// Follows local JSON Pointer <c>$ref</c> chains (for example
    /// <c>#/$defs/Address</c> or <c>#/definitions/Address</c>). External or
    /// unresolvable references leave the schema as-is.
    /// </summary>
    public JsonElement Resolve(JsonElement schema)
    {
        var current = schema;
        HashSet<string>? visited = null;

        while (current.ValueKind == JsonValueKind.Object &&
               current.TryGetProperty("$ref", out var referenceElement) &&
               referenceElement.ValueKind == JsonValueKind.String)
        {
            var reference = referenceElement.GetString();
            if (string.IsNullOrEmpty(reference) ||
                !reference.StartsWith('#'))
            {
                break;
            }

            visited ??= new HashSet<string>(StringComparer.Ordinal);
            if (!visited.Add(reference))
            {
                // Cyclic reference chain; stop at the current schema.
                break;
            }

            if (!TryResolveReference(reference, out var target))
            {
                break;
            }

            current = target;
        }

        return current;
    }

    /// <summary>
    /// Returns true when the schema declares a <c>properties</c> object. The
    /// resulting dictionary unions local properties with properties declared
    /// by a resolved <c>$ref</c> target; local declarations take precedence.
    /// </summary>
    public bool TryGetProperties(
        JsonElement schema,
        out IReadOnlyDictionary<string, JsonElement> properties)
    {
        Dictionary<string, JsonElement>? collected = null;

        foreach (var layer in GetSchemaLayers(schema))
        {
            if (layer.ValueKind != JsonValueKind.Object ||
                !layer.TryGetProperty("properties", out var propertiesElement) ||
                propertiesElement.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            collected ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in propertiesElement.EnumerateObject())
            {
                collected.TryAdd(property.Name, property.Value);
            }
        }

        if (collected is null)
        {
            properties = EmptyProperties;
            return false;
        }

        properties = collected;
        return true;
    }

    /// <summary>
    /// Resolves the schema for an array item using Draft 2020-12
    /// <c>prefixItems</c> first and <c>items</c> for the remaining positions.
    /// The legacy positional array form of <c>items</c> is also understood.
    /// </summary>
    public bool TryGetItemSchema(
        JsonElement schema,
        int index,
        out JsonElement itemSchema)
    {
        if (TryGetLocalItemSchema(schema, index, out itemSchema))
        {
            return true;
        }

        var resolved = Resolve(schema);
        return TryGetLocalItemSchema(resolved, index, out itemSchema);
    }

    /// <summary>
    /// Evaluates a role-extension array such as <c>x-write-roles</c> or
    /// <c>x-read-roles</c>. Every extension found on the local schema and its
    /// resolved <c>$ref</c> target must have a case-insensitive intersection
    /// with the actor's roles.
    /// </summary>
    public bool IsAllowed(
        JsonElement schema,
        string roleExtensionName,
        IReadOnlyCollection<string> actorRoles)
    {
        foreach (var layer in GetSchemaLayers(schema))
        {
            if (layer.ValueKind != JsonValueKind.Object ||
                !layer.TryGetProperty(roleExtensionName, out var rolesElement))
            {
                continue;
            }

            if (rolesElement.ValueKind != JsonValueKind.Array)
            {
                // Malformed extensions are ignored; they are not a contract.
                continue;
            }

            var allowed = false;
            foreach (var role in rolesElement.EnumerateArray())
            {
                if (role.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var roleName = role.GetString();
                if (roleName is not null &&
                    actorRoles.Contains(roleName, StringComparer.OrdinalIgnoreCase))
                {
                    allowed = true;
                    break;
                }
            }

            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns true when any schema layer declares
    /// <c>"x-redact-mode": "omit"</c> (case-insensitive).
    /// </summary>
    public bool IsOmitRequested(JsonElement schema)
    {
        foreach (var layer in GetSchemaLayers(schema))
        {
            if (layer.ValueKind == JsonValueKind.Object &&
                layer.TryGetProperty("x-redact-mode", out var modeElement) &&
                modeElement.ValueKind == JsonValueKind.String &&
                string.Equals(
                    modeElement.GetString(),
                    "omit",
                    StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly IReadOnlyDictionary<string, JsonElement> EmptyProperties =
        new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    private IEnumerable<JsonElement> GetSchemaLayers(JsonElement schema)
    {
        yield return schema;

        var resolved = Resolve(schema);
        yield return resolved;
    }

    private bool TryResolveReference(string reference, out JsonElement target)
    {
        if (_referenceCache.TryGetValue(reference, out var cached))
        {
            if (cached is JsonElement cachedElement)
            {
                target = cachedElement;
                return true;
            }

            target = default;
            return false;
        }

        JsonElement? resolved = null;

        if (reference == "#")
        {
            resolved = _rootSchema;
        }
        else if (reference.StartsWith("#/", StringComparison.Ordinal))
        {
            if (TryWalkPointer(reference.AsSpan(2), out var pointerTarget))
            {
                resolved = pointerTarget;
            }
        }

        _referenceCache[reference] = resolved;
        if (resolved is JsonElement resolvedElement)
        {
            target = resolvedElement;
            return true;
        }

        target = default;
        return false;
    }

    private bool TryWalkPointer(ReadOnlySpan<char> pointer, out JsonElement target)
    {
        var current = _rootSchema;

        while (true)
        {
            var slashIndex = pointer.IndexOf('/');
            var rawToken = slashIndex < 0 ? pointer : pointer[..slashIndex];
            var token = UnescapePointerToken(rawToken.ToString());

            if (current.ValueKind == JsonValueKind.Object &&
                current.TryGetProperty(token, out var next))
            {
                current = next;
            }
            else if (current.ValueKind == JsonValueKind.Array &&
                     int.TryParse(
                         token,
                         NumberStyles.None,
                         CultureInfo.InvariantCulture,
                         out var index) &&
                     index >= 0 &&
                     index < current.GetArrayLength())
            {
                current = current[index];
            }
            else
            {
                target = default;
                return false;
            }

            if (slashIndex < 0)
            {
                break;
            }

            pointer = pointer[(slashIndex + 1)..];
        }

        target = current;
        return true;
    }

    private static string UnescapePointerToken(string token) =>
        token.Replace("~1", "/", StringComparison.Ordinal)
             .Replace("~0", "~", StringComparison.Ordinal);

    private static bool TryGetLocalItemSchema(
        JsonElement schema,
        int index,
        out JsonElement itemSchema)
    {
        itemSchema = default;

        if (schema.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (schema.TryGetProperty("prefixItems", out var prefixItems) &&
            prefixItems.ValueKind == JsonValueKind.Array &&
            index < prefixItems.GetArrayLength())
        {
            itemSchema = prefixItems[index];
            return true;
        }

        if (!schema.TryGetProperty("items", out var items))
        {
            return false;
        }

        if (items.ValueKind == JsonValueKind.Array)
        {
            if (index >= items.GetArrayLength())
            {
                return false;
            }

            itemSchema = items[index];
            return true;
        }

        itemSchema = items;
        return true;
    }
}