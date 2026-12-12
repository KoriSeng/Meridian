using Npgsql;
using NpgsqlTypes;

namespace Meridian.Persistence.Postgres;

internal static class PostgresPersistenceHelpers
{
    internal static NpgsqlParameter Text(string name, string? value) =>
        new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };

    internal static NpgsqlParameter Jsonb(string name, string? value) =>
        new(name, NpgsqlDbType.Jsonb) { Value = (object?)value ?? DBNull.Value };

    internal static NpgsqlParameter Uuid(string name, Guid value) =>
        new(name, NpgsqlDbType.Uuid) { Value = value };

    internal static NpgsqlParameter Uuid(string name, Guid? value) =>
        new(name, NpgsqlDbType.Uuid) { Value = value.HasValue ? value.Value : DBNull.Value };

    internal static NpgsqlParameter Int(string name, int value) =>
        new(name, NpgsqlDbType.Integer) { Value = value };

    internal static NpgsqlParameter Int(string name, int? value) =>
        new(name, NpgsqlDbType.Integer) { Value = value.HasValue ? value.Value : DBNull.Value };

    internal static NpgsqlParameter TimestampTz(string name, DateTimeOffset value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value.UtcDateTime };

    internal static NpgsqlParameter TimestampTz(string name, DateTimeOffset? value) =>
        new(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.HasValue ? value.Value.UtcDateTime : DBNull.Value
        };

    internal static NpgsqlParameter TextArray(string name, IReadOnlyList<string> value) =>
        new(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = value.ToArray() };

    internal static string GetString(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal)
            ? throw new InvalidDataException($"Column '{column}' was unexpectedly NULL.")
            : reader.GetString(ordinal);
    }

    internal static string? GetNullableString(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    internal static Guid GetGuid(this NpgsqlDataReader reader, string column) =>
        reader.GetGuid(reader.GetOrdinal(column));

    internal static int GetInt32(this NpgsqlDataReader reader, string column) =>
        reader.GetInt32(reader.GetOrdinal(column));

    internal static Guid? GetNullableGuid(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);
    }

    internal static int? GetNullableInt32(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    internal static DateTimeOffset GetDateTimeOffset(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        var utc = DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc);
        return new DateTimeOffset(utc);
    }

    internal static DateTimeOffset? GetNullableDateTimeOffset(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var utc = DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc);
        return new DateTimeOffset(utc);
    }

    internal static string[] GetStringArray(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal)
            ? []
            : reader.GetFieldValue<string[]>(ordinal);
    }

    internal static NpgsqlCommand CreateCommand(ITenantDbSession session, string sql)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new NpgsqlCommand(sql, session.Connection, session.Transaction);
    }
}
