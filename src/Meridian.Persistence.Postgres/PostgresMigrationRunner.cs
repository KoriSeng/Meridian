using System.Text;
using Npgsql;

namespace Meridian.Persistence.Postgres;

/// <summary>
/// Applies embedded SQL migrations in lexical order under a session-level
/// <c>pg_advisory_lock</c>. Applied versions are recorded in
/// <c>schema_migrations</c>.
/// </summary>
public sealed class PostgresMigrationRunner
{
    private const string MigrationResourcePrefix = "Meridian.Persistence.Postgres.Migrations.";
    private const long AdvisoryLockKey = 0x4D4552494449414EL; // "MERIDIAN"

    private static readonly string[] MigrationResources = typeof(PostgresMigrationRunner)
        .Assembly
        .GetManifestResourceNames()
        .Where(name => name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToArray();

    private readonly string _connectionString;

    public PostgresMigrationRunner(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_lock(@lockKey);", connection))
        {
            lockCommand.Parameters.AddWithValue("lockKey", AdvisoryLockKey);
            await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await EnsureMigrationTableAsync(connection, cancellationToken).ConfigureAwait(false);
            var appliedVersions = await ReadAppliedVersionsAsync(connection, cancellationToken).ConfigureAwait(false);

            foreach (var resourceName in MigrationResources)
            {
                var version = GetMigrationVersion(resourceName);
                if (appliedVersions.Contains(version))
                {
                    continue;
                }

                var sql = await ReadMigrationSqlAsync(resourceName, cancellationToken).ConfigureAwait(false);
                await ApplyMigrationAsync(connection, version, sql, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await using var unlockCommand = new NpgsqlCommand("SELECT pg_advisory_unlock(@lockKey);", connection);
            unlockCommand.Parameters.AddWithValue("lockKey", AdvisoryLockKey);
            await unlockCommand.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task EnsureMigrationTableAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        const string sql = """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version text PRIMARY KEY,
                applied_at timestamptz NOT NULL DEFAULT now()
            );
            """;

        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<HashSet<string>> ReadAppliedVersionsAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        var appliedVersions = new HashSet<string>(StringComparer.Ordinal);

        await using var command = new NpgsqlCommand("SELECT version FROM schema_migrations;", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            appliedVersions.Add(reader.GetString(0));
        }

        return appliedVersions;
    }

    private static async Task ApplyMigrationAsync(
        NpgsqlConnection connection,
        string version,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await using (var migrationCommand = new NpgsqlCommand(sql, connection, transaction))
            {
                migrationCommand.CommandTimeout = 300;
                await migrationCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var recordCommand = new NpgsqlCommand(
                "INSERT INTO schema_migrations (version) VALUES (@version);",
                connection,
                transaction))
            {
                recordCommand.Parameters.AddWithValue("version", version);
                await recordCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static string GetMigrationVersion(string resourceName)
    {
        var fileName = resourceName.StartsWith(MigrationResourcePrefix, StringComparison.Ordinal)
            ? resourceName[MigrationResourcePrefix.Length..]
            : resourceName;

        return fileName.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^4]
            : fileName;
    }

    private static async Task<string> ReadMigrationSqlAsync(
        string resourceName,
        CancellationToken cancellationToken)
    {
        var assembly = typeof(PostgresMigrationRunner).Assembly;
        await using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded migration '{resourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }
}
