using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Meridian.Forms;

/// <summary>
/// JsonSchema.Net evaluates the <c>items</c> tail after <c>prefixItems</c> as
/// a sliced sub-array, so its <c>InstanceLocation</c> values are relative to
/// that slice. This helper replays the evaluation path against the schema and
/// adds the <c>prefixItems</c> offset back, producing absolute RFC 6901
/// pointers for validation errors.
/// </summary>
internal static class FormValidationPathCorrector
{
    public static string Correct(
        string instancePointer,
        string? evaluationPath,
        JsonElement rootSchema)
    {
        if (string.IsNullOrEmpty(evaluationPath) || evaluationPath == "/")
        {
            return instancePointer;
        }

        var instanceTokens = SplitPointer(instancePointer);
        var evaluationTokens = SplitPointer(evaluationPath);
        if (evaluationTokens.Count == 0)
        {
            return instancePointer;
        }

        var navigator = new FormSchemaNavigator(rootSchema);
        var currentSchema = rootSchema;
        var correctedTokens = new List<string>(instanceTokens.Count);
        var position = 0;

        for (var i = 0; i < evaluationTokens.Count; i++)
        {
            var token = evaluationTokens[i];

            switch (token)
            {
                case "$ref":
                case "$dynamicRef":
                    currentSchema = navigator.Resolve(currentSchema);
                    break;

                case "properties":
                case "patternProperties":
                    if (i + 1 >= evaluationTokens.Count)
                    {
                        return instancePointer;
                    }

                    var propertyName = evaluationTokens[++i];
                    if (token == "properties")
                    {
                        if (!navigator.TryGetProperties(
                                currentSchema,
                                out var properties) ||
                            !properties.TryGetValue(propertyName, out currentSchema))
                        {
                            return instancePointer;
                        }
                    }
                    else if (!TryGetNamedChild(
                                 navigator,
                                 currentSchema,
                                 token,
                                 propertyName,
                                 out currentSchema))
                    {
                        return instancePointer;
                    }

                    CopyToken(instanceTokens, correctedTokens, ref position);
                    break;

                case "prefixItems":
                    if (i + 1 >= evaluationTokens.Count)
                    {
                        return instancePointer;
                    }

                    var prefixIndex = evaluationTokens[++i];
                    if (!TryGetIndexedChild(
                            navigator,
                            currentSchema,
                            "prefixItems",
                            prefixIndex,
                            out currentSchema))
                    {
                        return instancePointer;
                    }

                    CopyToken(instanceTokens, correctedTokens, ref position);
                    break;

                case "items":
                    var itemsParent = navigator.Resolve(currentSchema);
                    if (itemsParent.ValueKind != JsonValueKind.Object ||
                        !itemsParent.TryGetProperty("items", out var itemsSchema))
                    {
                        return instancePointer;
                    }

                    var tailOffset = 0;
                    if (itemsParent.TryGetProperty(
                            "prefixItems",
                            out var prefixItems) &&
                        prefixItems.ValueKind == JsonValueKind.Array)
                    {
                        tailOffset = prefixItems.GetArrayLength();
                    }

                    currentSchema = itemsSchema;

                    // JsonSchema.Net names the in-place items subschema "items".
                    if (i + 1 < evaluationTokens.Count &&
                        evaluationTokens[i + 1] == "items")
                    {
                        i++;
                    }

                    CopyIndexToken(
                        instanceTokens,
                        correctedTokens,
                        ref position,
                        tailOffset);
                    break;

                case "contains":
                    if (!TryGetKeywordChild(
                            navigator,
                            currentSchema,
                            "contains",
                            out currentSchema))
                    {
                        return instancePointer;
                    }

                    CopyToken(instanceTokens, correctedTokens, ref position);
                    break;

                case "additionalProperties":
                case "unevaluatedProperties":
                case "propertyNames":
                    if (!TryGetKeywordChild(
                            navigator,
                            currentSchema,
                            token,
                            out currentSchema))
                    {
                        return instancePointer;
                    }

                    CopyToken(instanceTokens, correctedTokens, ref position);
                    break;

                case "allOf":
                case "anyOf":
                case "oneOf":
                    if (i + 1 < evaluationTokens.Count &&
                        int.TryParse(
                            evaluationTokens[i + 1],
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out _))
                    {
                        i++;
                        if (!TryGetIndexedChild(
                                navigator,
                                currentSchema,
                                token,
                                evaluationTokens[i],
                                out currentSchema))
                        {
                            return instancePointer;
                        }
                    }

                    // Applicators operate on the same instance location.
                    break;

                case "if":
                case "then":
                case "else":
                case "not":
                    if (!TryGetKeywordChild(
                            navigator,
                            currentSchema,
                            token,
                            out currentSchema))
                    {
                        return instancePointer;
                    }

                    break;

                case "dependentSchemas":
                case "dependencies":
                    if (i + 1 >= evaluationTokens.Count)
                    {
                        return instancePointer;
                    }

                    var dependentName = evaluationTokens[++i];
                    if (!TryGetNamedChild(
                            navigator,
                            currentSchema,
                            token,
                            dependentName,
                            out currentSchema))
                    {
                        return instancePointer;
                    }

                    break;

                default:
                    return instancePointer;
            }
        }

        while (position < instanceTokens.Count)
        {
            correctedTokens.Add(instanceTokens[position]);
            position++;
        }

        return BuildPointer(correctedTokens);
    }

    private static bool TryGetNamedChild(
        FormSchemaNavigator navigator,
        JsonElement schema,
        string keyword,
        string childName,
        out JsonElement child)
    {
        var resolved = navigator.Resolve(schema);
        if (resolved.ValueKind == JsonValueKind.Object &&
            resolved.TryGetProperty(keyword, out var container) &&
            container.ValueKind == JsonValueKind.Object &&
            container.TryGetProperty(childName, out child))
        {
            return true;
        }

        child = default;
        return false;
    }

    private static bool TryGetIndexedChild(
        FormSchemaNavigator navigator,
        JsonElement schema,
        string keyword,
        string indexToken,
        out JsonElement child)
    {
        var resolved = navigator.Resolve(schema);
        if (resolved.ValueKind == JsonValueKind.Object &&
            resolved.TryGetProperty(keyword, out var container) &&
            container.ValueKind == JsonValueKind.Array &&
            int.TryParse(
                indexToken,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var index) &&
            index >= 0 &&
            index < container.GetArrayLength())
        {
            child = container[index];
            return true;
        }

        child = default;
        return false;
    }

    private static bool TryGetKeywordChild(
        FormSchemaNavigator navigator,
        JsonElement schema,
        string keyword,
        out JsonElement child)
    {
        var resolved = navigator.Resolve(schema);
        if (resolved.ValueKind == JsonValueKind.Object &&
            resolved.TryGetProperty(keyword, out child))
        {
            return true;
        }

        child = default;
        return false;
    }

    private static void CopyToken(
        IReadOnlyList<string> source,
        List<string> destination,
        ref int position)
    {
        if (position >= source.Count)
        {
            return;
        }

        destination.Add(source[position]);
        position++;
    }

    private static void CopyIndexToken(
        IReadOnlyList<string> source,
        List<string> destination,
        ref int position,
        int tailOffset)
    {
        if (position >= source.Count)
        {
            return;
        }

        var token = source[position];
        position++;

        if (tailOffset > 0 &&
            int.TryParse(
                token,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var index))
        {
            destination.Add(
                (index + tailOffset).ToString(CultureInfo.InvariantCulture));
            return;
        }

        destination.Add(token);
    }

    private static List<string> SplitPointer(string? pointer)
    {
        var tokens = new List<string>();
        if (string.IsNullOrEmpty(pointer) || pointer == "/")
        {
            return tokens;
        }

        var span = pointer.AsSpan();
        if (span[0] != '/')
        {
            tokens.Add(Unescape(pointer));
            return tokens;
        }

        var start = 1;
        while (start <= span.Length)
        {
            var remaining = span[start..];
            var slash = remaining.IndexOf('/');
            if (slash < 0)
            {
                tokens.Add(Unescape(remaining.ToString()));
                break;
            }

            tokens.Add(Unescape(remaining[..slash].ToString()));
            start += slash + 1;
        }

        return tokens;
    }

    private static string BuildPointer(IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0)
        {
            return "/";
        }

        var builder = new StringBuilder();
        foreach (var token in tokens)
        {
            builder.Append('/');
            builder.Append(FormJsonPointer.Escape(token));
        }

        return builder.ToString();
    }

    private static string Unescape(string token) =>
        token.Replace("~1", "/", StringComparison.Ordinal)
             .Replace("~0", "~", StringComparison.Ordinal);
}