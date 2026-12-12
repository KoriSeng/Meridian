using System.Net;
using System.Text.Json;
using Meridian.Persistence.Postgres;
using Meridian.Persistence.Postgres.Repositories;
using Xunit;

namespace Meridian.Integration.Tests;

[Collection("MeridianIntegration")]
public sealed class EndToEndOutboxExecutionTests
{
    private readonly MeridianIntegrationFixture _fixture;

    public EndToEndOutboxExecutionTests(MeridianIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task VendorOnboarding_HighRisk_FlowsThroughOutboxAndSuspendsOnExecApproval()
    {
        var token = await _fixture.MintTokenAsync("tenant-a:submitter");
        using var client = _fixture.CreateClient(token);

        var runId = await IntegrationTestHelpers.CreateVendorRunAsync(client);
        var submissionId = await IntegrationTestHelpers.SubmitIntakeAsync(
            client,
            runId,
            new
            {
                companyName = "High Risk Ltd",
                countryCode = "RU",
                taxId = "99-1234567",
                undeclaredEvil = true,
                internalRiskNotes = "override"
            });

        var sessions = new TenantDbSessionFactory(_fixture.AppConnectionString);
        await using (var session = await sessions.CreateAsync(
                         Guid.Parse(MeridianIntegrationFixture.TenantAId)))
        {
            var submission = await new FormSubmissionRepository().GetByIdAsync(
                session,
                submissionId);
            Assert.NotNull(submission);

            using var data = JsonDocument.Parse(submission!.DataJson);
            Assert.False(data.RootElement.TryGetProperty(
                "undeclaredEvil",
                out _));
            Assert.False(data.RootElement.TryGetProperty(
                "internalRiskNotes",
                out _));
            Assert.Equal(
                "99-1234567",
                data.RootElement.GetProperty("taxId").GetString());
            await session.CommitAsync();
        }

        var deadline = DateTime.UtcNow.AddSeconds(60);
        JsonElement run = default;
        while (DateTime.UtcNow < deadline)
        {
            run = await GetRunAsync(client, runId);
            var status = run.GetProperty("status").GetString();
            var currentNode = run.GetProperty("currentNodeId").GetString();

            if (status == "Suspended" && currentNode == "exec_approval")
            {
                break;
            }

            if (status is "Failed" or "Completed")
            {
                Assert.Fail(
                    $"Run reached unexpected terminal state '{status}': " +
                    run.GetRawText());
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }

        Assert.Equal("Suspended", run.GetProperty("status").GetString());
        Assert.Equal(
            "exec_approval",
            run.GetProperty("currentNodeId").GetString());

        using var auditResponse = await client.GetAsync(
            $"/api/v1/runs/{runId}/audit");
        Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
        using var auditDocument = JsonDocument.Parse(
            await auditResponse.Content.ReadAsStringAsync());
        var events = auditDocument.RootElement
            .EnumerateArray()
            .Select(element => element.Clone())
            .ToList();
        var eventTypes = events
            .Select(element => element.GetProperty("eventType").GetString())
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains(WorkflowAuditNames.RunCreated, eventTypes);
        Assert.Contains(WorkflowAuditNames.FormSubmitted, eventTypes);
        Assert.Contains(WorkflowAuditNames.ActivitySucceeded, eventTypes);
        Assert.Contains(WorkflowAuditNames.EdgeEvaluated, eventTypes);
        Assert.Contains(WorkflowAuditNames.StepSuspended, eventTypes);
        Assert.Contains(
            events,
            element => element.TryGetProperty("traceParent", out var traceParent) &&
                       traceParent.ValueKind == JsonValueKind.String &&
                       traceParent.GetString()!.StartsWith(
                           "00-",
                           StringComparison.Ordinal));
    }

    private static async Task<JsonElement> GetRunAsync(
        HttpClient client,
        Guid runId)
    {
        using var response = await client.GetAsync($"/api/v1/runs/{runId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static class WorkflowAuditNames
    {
        public const string RunCreated = "RunCreated";
        public const string FormSubmitted = "FormSubmitted";
        public const string ActivitySucceeded = "ActivitySucceeded";
        public const string EdgeEvaluated = "EdgeEvaluated";
        public const string StepSuspended = "StepSuspended";
    }
}
