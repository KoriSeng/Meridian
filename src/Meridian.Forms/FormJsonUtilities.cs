using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace Meridian.Forms;

internal static class FormJsonPointer
{
    public static string Append(string pointer, string token) =>
        string.Concat(pointer, "/", Escape(token));

    public static string Append(string pointer, int index) =>
        string.Concat(
            pointer,
            "/",
            index.ToString(CultureInfo.InvariantCulture));

    public static string Escape(string token) =>
        token.Replace("~", "~0", StringComparison.Ordinal)
             .Replace("/", "~1", StringComparison.Ordinal);
}

internal static class FormJsonWriting
{
    public static JsonElement WriteToElement(Action<Utf8JsonWriter> write)
    {
        ArgumentNullException.ThrowIfNull(write);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }
}