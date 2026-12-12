using Npgsql;

namespace Meridian.Persistence.Postgres;

/// <summary>
/// A tenant-scoped database transaction. The tenant id is applied with
/// <c>set_config('app.tenant_id', ..., true)</c>, which is local to this
/// transaction and therefore safe to parameterize.
/// </summary>
public interface ITenantDbSession : IAsyncDisposable
{
    Guid TenantId { get; }

    NpgsqlConnection Connection { get; }

    NpgsqlTransaction Transaction { get; }

    Task CommitAsync(CancellationToken cancellationToken = default);

    Task RollbackAsync(CancellationToken cancellationToken = default);
}

public interface ITenantDbSessionFactory
{
    Task<ITenantDbSession> CreateAsync(Guid tenantId, CancellationToken cancellationToken = default);
}

public sealed class TenantDbSessionFactory : ITenantDbSessionFactory
{
    private readonly string _connectionString;

    public TenantDbSessionFactory(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public async Task<ITenantDbSession> CreateAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant-scoped session requires a non-empty tenant id.", nameof(tenantId));
        }

        var connection = new NpgsqlConnection(_connectionString);
        NpgsqlTransaction? transaction = null;

        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await using var command = new NpgsqlCommand(
                "SELECT set_config('app.tenant_id', @tenantId, true);",
                connection,
                transaction);
            command.Parameters.Add(PostgresPersistenceHelpers.Text("tenantId", tenantId.ToString()));
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

            return new TenantDbSession(tenantId, connection, transaction);
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }

            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

internal sealed class TenantDbSession : ITenantDbSession
{
    private bool _completed;
    private bool _disposed;

    internal TenantDbSession(Guid tenantId, NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        TenantId = tenantId;
        Connection = connection;
        Transaction = transaction;
    }

    public Guid TenantId { get; }

    public NpgsqlConnection Connection { get; }

    public NpgsqlTransaction Transaction { get; }

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_completed)
        {
            return;
        }

        await Transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        _completed = true;
    }

    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_completed)
        {
            return;
        }

        await Transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        _completed = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (!_completed)
        {
            try
            {
                await Transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The connection/transaction has already been completed or broken.
            }
            catch (NpgsqlException)
            {
                // The connection is broken; disposing it below is sufficient.
            }
        }

        await Transaction.DisposeAsync().ConfigureAwait(false);
        await Connection.DisposeAsync().ConfigureAwait(false);
    }
}
