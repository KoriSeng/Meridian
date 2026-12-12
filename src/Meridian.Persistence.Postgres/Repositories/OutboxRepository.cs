using Meridian.Persistence.Postgres.Models;
using Npgsql;

namespace Meridian.Persistence.Postgres.Repositories;

public sealed class OutboxRepository
{
    private const string Columns =
        "id, tenant_id, message_type, routing_key, payload_json, traceparent, tracestate, status, attempts, available_at, locked_until, locked_by, last_error, created_at, published_at";

    private readonly string _connectionString;

    public OutboxRepository(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public async Task<Guid> EnqueueAsync(
        ITenantDbSession session,
        string messageType,
        string routingKey,
        string payloadJson,
        string? traceParent = null,
        string? traceState = null,
        DateTimeOffset? availableAt = null,
        CancellationToken cancellationToken = default,
        Guid? messageId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageType);
        ArgumentException.ThrowIfNullOrWhiteSpace(routingKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);

        var id = messageId ?? Guid.NewGuid();
        const string sql = """
            INSERT INTO outbox_messages
                (id, tenant_id, message_type, routing_key, payload_json, traceparent, tracestate, status, available_at)
            VALUES
                (@id, @tenantId, @messageType, @routingKey, @payloadJson, @traceParent, @traceState, 'Pending', @availableAt);
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("id", id));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("messageType", messageType));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("routingKey", routingKey));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("payloadJson", payloadJson));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("traceParent", traceParent));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("traceState", traceState));
        command.Parameters.Add(PostgresPersistenceHelpers.TimestampTz("availableAt", availableAt ?? DateTimeOffset.UtcNow));

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    public async Task<IReadOnlyList<OutboxMessageRecord>> ClaimBatchAsync(
        int batchSize,
        string workerId,
        int lockSeconds,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lockSeconds);

        var sql = $"""
            SELECT {Columns}
            FROM meridian_claim_outbox_batch(@batchSize, @workerId, @lockSeconds);
            """;

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(PostgresPersistenceHelpers.Int("batchSize", batchSize));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("workerId", workerId));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("lockSeconds", lockSeconds));

        var results = new List<OutboxMessageRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(reader.MapOutboxMessage());
        }

        return results;
    }

    public async Task MarkPublishedAsync(
        Guid tenantId,
        Guid messageId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT meridian_mark_outbox_published(@tenantId, @messageId);",
            connection);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", tenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("messageId", messageId));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkRetryAsync(
        Guid tenantId,
        Guid messageId,
        string error,
        int delaySeconds,
        int maxAttempts,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT meridian_mark_outbox_retry(@tenantId, @messageId, @error, @delaySeconds, @maxAttempts);",
            connection);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", tenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("messageId", messageId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("error", error));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("delaySeconds", delaySeconds));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("maxAttempts", maxAttempts));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
