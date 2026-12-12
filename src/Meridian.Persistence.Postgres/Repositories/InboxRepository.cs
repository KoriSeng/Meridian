using Npgsql;

namespace Meridian.Persistence.Postgres.Repositories;

public sealed class InboxRepository
{
    public async Task<bool> TryMarkProcessedAsync(
        ITenantDbSession session,
        Guid messageId,
        string consumerName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerName);

        const string sql = """
            INSERT INTO inbox_processed (tenant_id, message_id, consumer_name)
            VALUES (@tenantId, @messageId, @consumerName)
            ON CONFLICT (tenant_id, message_id) DO NOTHING;
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("messageId", messageId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("consumerName", consumerName));

        var inserted = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return inserted == 1;
    }
}
