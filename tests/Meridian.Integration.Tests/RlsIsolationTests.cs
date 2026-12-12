using System.Globalization;
using Meridian.Persistence.Postgres;
using Meridian.Persistence.Postgres.Repositories;
using Npgsql;
using Xunit;

namespace Meridian.Integration.Tests;

[Collection("MeridianIntegration")]
public sealed class RlsIsolationTests
{
    private readonly MeridianIntegrationFixture _fixture;

    public RlsIsolationTests(MeridianIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task TenantB_CannotReadOrMutate_TenantARows_And_UnsetTenantFailsClosed()
    {
        var tenantA = Guid.Parse(MeridianIntegrationFixture.TenantAId);
        var tenantB = Guid.Parse(MeridianIntegrationFixture.TenantBId);
        var sessions = new TenantDbSessionFactory(_fixture.AppConnectionString);
        var runs = new WorkflowRunRepository();
        var steps = new WorkflowStepRepository();
        var submissions = new FormSubmissionRepository();

        Guid runId;
        Guid stepId;
        Guid submissionId;

        await using (var session = await sessions.CreateAsync(tenantA))
        {
            var run = await runs.CreateAsync(
                session,
                "rls-isolation-test",
                1,
                "{}",
                "rls-test-user",
                status: "Running",
                currentNodeId: "node1");
            runId = run.Id;

            var step = await steps.InsertAsync(
                session,
                runId,
                "node1",
                "activity",
                "Running",
                attempt: 1,
                idempotencyKey: $"{runId}:node1:1");
            stepId = step.Id;

            var submission = await submissions.InsertAsync(
                session,
                "rls-form",
                1,
                "{\"secret\":true}",
                "rls-test-user",
                new[] { "procurement.analyst" },
                runId,
                stepId);
            submissionId = submission.Id;

            await session.CommitAsync();
        }

        await using (var session = await sessions.CreateAsync(tenantB))
        {
            Assert.Equal(
                0,
                await CountAsync(session, "workflow_runs", runId));
            Assert.Equal(
                0,
                await CountAsync(session, "workflow_steps", stepId));
            Assert.Equal(
                0,
                await CountAsync(session, "form_submissions", submissionId));

            Assert.Equal(
                0,
                await ExecuteAsync(
                    session,
                    "UPDATE workflow_runs SET status = 'Failed' WHERE id = @id",
                    runId));
            Assert.Equal(
                0,
                await ExecuteAsync(
                    session,
                    "UPDATE workflow_steps SET status = 'Failed' WHERE id = @id",
                    stepId));
            Assert.Equal(
                0,
                await ExecuteAsync(
                    session,
                    "UPDATE form_submissions SET submitted_by = 'attacker' WHERE id = @id",
                    submissionId));

            Assert.Equal(
                0,
                await ExecuteAsync(
                    session,
                    "DELETE FROM workflow_runs WHERE id = @id",
                    runId));
            Assert.Equal(
                0,
                await ExecuteAsync(
                    session,
                    "DELETE FROM workflow_steps WHERE id = @id",
                    stepId));
            Assert.Equal(
                0,
                await ExecuteAsync(
                    session,
                    "DELETE FROM form_submissions WHERE id = @id",
                    submissionId));

            await session.CommitAsync();
        }

        await using (var session = await sessions.CreateAsync(tenantA))
        {
            Assert.Equal(
                1,
                await CountAsync(session, "workflow_runs", runId));
            Assert.Equal(
                "Running",
                await ScalarStringAsync(
                    session,
                    "SELECT status FROM workflow_runs WHERE id = @id",
                    runId));
            await session.CommitAsync();
        }

        // No app.tenant_id set on this connection: RLS must fail closed.
        await using var unscoped = new NpgsqlConnection(
            _fixture.AppConnectionString);
        await unscoped.OpenAsync();
        Assert.Equal(
            0,
            await CountAsync(unscoped, null, "workflow_runs", runId));
        Assert.Equal(
            0,
            await CountAsync(unscoped, null, "workflow_steps", stepId));
        Assert.Equal(
            0,
            await CountAsync(unscoped, null, "form_submissions", submissionId));
    }

    private static async Task<int> CountAsync(
        ITenantDbSession session,
        string table,
        Guid id) =>
        Convert.ToInt32(
            await ScalarAsync(
                session.Connection,
                session.Transaction,
                $"SELECT count(*) FROM {table} WHERE id = @id",
                id).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

    private static async Task<int> CountAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string table,
        Guid id) =>
        Convert.ToInt32(
            await ScalarAsync(
                connection,
                transaction,
                $"SELECT count(*) FROM {table} WHERE id = @id",
                id).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

    private static async Task<int> ExecuteAsync(
        ITenantDbSession session,
        string sql,
        Guid id)
    {
        await using var command = new NpgsqlCommand(
            sql,
            session.Connection,
            session.Transaction);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static async Task<string?> ScalarStringAsync(
        ITenantDbSession session,
        string sql,
        Guid id) =>
        (string?)await ScalarAsync(
            session.Connection,
            session.Transaction,
            sql,
            id).ConfigureAwait(false);

    private static async Task<object?> ScalarAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string sql,
        Guid id)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync().ConfigureAwait(false);
    }
}