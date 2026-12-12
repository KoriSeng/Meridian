using System.Text.Json;
using Meridian.Abstractions.Activities;
using Meridian.Engine;
using Meridian.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meridian.Engine.Tests;

public sealed class WorkflowExecutionEngineTests
{
    private static readonly ActorContext Submitter =
        new("sam", new[] { "procurement.analyst" }, "Sam Submitter");

    private static readonly ActorContext Approver =
        new("rita", new[] { "risk.officer" }, "Rita Risk");

    [Fact]
    public async Task Vendor_onboarding_suspends_on_high_risk_and_resumes_to_completion()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<RiskCheckActivity>();
        harness.Publish(TestWorkflowFactory.VendorOnboarding());

        var run = await harness.StartRunAsync(
            "vendor-onboarding",
            new { },
            Submitter);

        Assert.Equal(WorkflowRunStatus.Suspended, run.Status);
        Assert.Equal("intake_form", run.CurrentNodeId);
        var intake = harness.GetStep(run.RunId, "intake_form");
        Assert.Equal(WorkflowStepStatus.Suspended, intake.Status);
        Assert.Equal("vendor-profile", intake.FormKey);
        Assert.Equal(1, intake.FormVersion);
        Assert.Equal(new[] { "procurement.analyst" }, intake.AssignedRoles);

        run = await harness.SubmitFormAsync(
            run.RunId,
            "intake_form",
            new { CompanyName = "High Risk Ltd", CountryCode = "US" },
            Submitter);

        Assert.Equal(WorkflowRunStatus.Suspended, run.Status);
        Assert.Equal("exec_approval", run.CurrentNodeId);

        var risk = harness.GetStep(run.RunId, "sanctions_check");
        Assert.Equal(WorkflowStepStatus.Succeeded, risk.Status);
        Assert.Equal(
            85,
            risk.Output!.Value.GetProperty("riskScore").GetInt32());
        Assert.Equal(
            $"{run.RunId}:sanctions_check:1",
            risk.IdempotencyKey);

        var approval = harness.GetStep(run.RunId, "exec_approval");
        Assert.Equal(WorkflowStepStatus.Suspended, approval.Status);
        Assert.Equal("risk-signoff", approval.FormKey);
        Assert.Equal(new[] { "risk.officer" }, approval.AssignedRoles);

        var audit = harness.GetAuditEvents(run.RunId);
        Assert.Contains(audit, e => e.EventType == WorkflowAuditEventTypes.RunCreated);
        Assert.Contains(audit, e => e.EventType == WorkflowAuditEventTypes.StepSuspended);
        Assert.Contains(audit, e => e.EventType == WorkflowAuditEventTypes.FormSubmitted);
        Assert.Contains(audit, e => e.EventType == WorkflowAuditEventTypes.ExpressionEvaluated);
        Assert.Contains(audit, e => e.EventType == WorkflowAuditEventTypes.EdgeEvaluated);
        Assert.Contains(audit, e => e.EventType == WorkflowAuditEventTypes.ActivitySucceeded);

        run = await harness.SubmitFormAsync(
            run.RunId,
            "exec_approval",
            new { Decision = "approved", Notes = "ok" },
            Approver);

        Assert.Equal(WorkflowRunStatus.Completed, run.Status);
        Assert.NotNull(run.CompletedAt);
        Assert.Equal(
            "approved",
            harness.GetStep(run.RunId, "exec_approval")
                .Output!.Value.GetProperty("decision").GetString());
        Assert.Contains(
            harness.GetAuditEvents(run.RunId),
            e => e.EventType == WorkflowAuditEventTypes.RunCompleted);
    }

    [Fact]
    public async Task Vendor_onboarding_completes_directly_when_risk_is_below_threshold()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<RiskCheckActivity>();
        harness.Publish(TestWorkflowFactory.VendorOnboarding());

        var run = await harness.StartRunAsync(
            "vendor-onboarding",
            new { },
            Submitter);
        run = await harness.SubmitFormAsync(
            run.RunId,
            "intake_form",
            new { CompanyName = "Acme Widgets", CountryCode = "US" },
            Submitter);

        Assert.Equal(WorkflowRunStatus.Completed, run.Status);
        Assert.Equal(
            20,
            harness.GetStep(run.RunId, "sanctions_check")
                .Output!.Value.GetProperty("riskScore").GetInt32());
        Assert.Null(run.GetStep("exec_approval"));
        Assert.Contains(
            harness.GetAuditEvents(run.RunId),
            e => e.EventType == WorkflowAuditEventTypes.EdgeEvaluated);
    }

    [Fact]
    public async Task Human_form_resume_rejects_unauthorized_actor_case_insensitively()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<RiskCheckActivity>();
        harness.Publish(TestWorkflowFactory.VendorOnboarding());

        var run = await harness.StartRunAsync(
            "vendor-onboarding",
            new { },
            Submitter);

        var outsider = new ActorContext("olive", new[] { "intern" });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            harness.SubmitFormAsync(
                run.RunId,
                "intake_form",
                new { CompanyName = "Acme", CountryCode = "US" },
                outsider));

        // The run is unchanged and an authorized, differently-cased role works.
        Assert.Equal(WorkflowRunStatus.Suspended, harness.GetRun(run.RunId).Status);
        var mixedCase = new ActorContext(
            "sam2",
            new[] { "Procurement.Analyst" });
        run = await harness.SubmitFormAsync(
            run.RunId,
            "intake_form",
            new { CompanyName = "High Risk Ltd", CountryCode = "US" },
            mixedCase);

        Assert.Equal("exec_approval", run.CurrentNodeId);
    }

    [Fact]
    public async Task RetryAfter_advances_with_time_and_succeeds_on_third_attempt()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<RetryThenSucceedActivity>();
        var definition = RetryDefinition(
            "test.retry-then-succeed",
            new RetryPolicy(MaxAttempts: 3, BackoffSeconds: 5));
        harness.Publish(definition);

        var run = await harness.StartRunAsync(
            "retry-flow",
            new { value = "payload" },
            new ActorContext("system", new[] { "tester" }));

        var step = harness.GetStep(run.RunId, "work");
        Assert.Equal(WorkflowRunStatus.Running, run.Status);
        Assert.Equal(WorkflowStepStatus.Retrying, step.Status);
        Assert.Equal(1, step.Attempt);
        Assert.Equal($"{run.RunId}:work:1", step.IdempotencyKey);
        Assert.NotNull(step.NextRetryAt);

        await harness.AdvanceTimeAsync(TimeSpan.FromSeconds(1), run.RunId);
        step = harness.GetStep(run.RunId, "work");
        Assert.Equal(WorkflowStepStatus.Retrying, step.Status);
        Assert.Equal(1, step.Attempt);

        await harness.AdvanceTimeAsync(TimeSpan.FromSeconds(1), run.RunId);
        step = harness.GetStep(run.RunId, "work");
        Assert.Equal(WorkflowStepStatus.Retrying, step.Status);
        Assert.Equal(2, step.Attempt);
        Assert.Equal($"{run.RunId}:work:2", step.IdempotencyKey);

        await harness.AdvanceTimeAsync(TimeSpan.FromSeconds(2), run.RunId);
        run = harness.GetRun(run.RunId);
        step = harness.GetStep(run.RunId, "work");

        Assert.Equal(WorkflowRunStatus.Completed, run.Status);
        Assert.Equal(WorkflowStepStatus.Succeeded, step.Status);
        Assert.Equal(3, step.Attempt);
        Assert.Equal($"{run.RunId}:work:3", step.IdempotencyKey);
        Assert.Equal(3, step.Output!.Value.GetProperty("attempt").GetInt32());
    }

    [Fact]
    public async Task RetryAfter_exhausting_max_attempts_marks_run_failed()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<AlwaysRetryActivity>();
        harness.Publish(
            RetryDefinition(
                "test.always-retry",
                new RetryPolicy(MaxAttempts: 2, BackoffSeconds: 1)));

        var run = await harness.StartRunAsync(
            "retry-flow",
            new { value = "payload" },
            new ActorContext("system", Array.Empty<string>()));

        await harness.AdvanceTimeAsync(TimeSpan.FromSeconds(2), run.RunId);
        run = harness.GetRun(run.RunId);
        var step = harness.GetStep(run.RunId, "work");

        Assert.Equal(WorkflowRunStatus.Failed, run.Status);
        Assert.Equal(WorkflowStepStatus.Failed, step.Status);
        Assert.Equal(2, step.Attempt);
        Assert.Contains("transient", step.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(step.NextRetryAt);
    }

    [Fact]
    public async Task Fail_is_terminal_even_when_retry_policy_exists()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<FailingActivity>();
        harness.Publish(
            RetryDefinition(
                "test.fail",
                new RetryPolicy(MaxAttempts: 5, BackoffSeconds: 1)));

        var run = await harness.StartRunAsync(
            "retry-flow",
            new { value = "payload" },
            new ActorContext("system", Array.Empty<string>()));

        var step = harness.GetStep(run.RunId, "work");
        Assert.Equal(WorkflowRunStatus.Failed, run.Status);
        Assert.Equal(WorkflowStepStatus.Failed, step.Status);
        Assert.Equal(1, step.Attempt);
        Assert.Contains("rejected", run.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unhandled_activity_exception_retries_when_policy_allows()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<ThrowingActivity>();
        harness.Publish(
            RetryDefinition(
                "test.throw",
                new RetryPolicy(MaxAttempts: 2, BackoffSeconds: 5)));

        var run = await harness.StartRunAsync(
            "retry-flow",
            new { value = "payload" },
            new ActorContext("system", Array.Empty<string>()));

        var step = harness.GetStep(run.RunId, "work");
        Assert.Equal(WorkflowStepStatus.Retrying, step.Status);
        Assert.Equal(1, step.Attempt);
        Assert.Contains("infrastructure", step.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        await harness.AdvanceTimeAsync(TimeSpan.FromSeconds(5), run.RunId);
        run = harness.GetRun(run.RunId);
        step = harness.GetStep(run.RunId, "work");

        Assert.Equal(WorkflowRunStatus.Failed, run.Status);
        Assert.Equal(WorkflowStepStatus.Failed, step.Status);
        Assert.Equal(2, step.Attempt);
    }

    [Fact]
    public async Task Version_pinned_run_uses_definition_snapshot_after_v2_publish()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<VersionOneActivity>();
        harness.AddActivity<VersionTwoActivity>();

        var v1 = VersionedDefinition(1, "test.v1");
        var v2 = VersionedDefinition(2, "test.v2");
        harness.Publish(v1);

        var run = await harness.StartRunAsync(
            "versioned",
            new { value = "pinned" },
            new ActorContext("system", Array.Empty<string>()));

        Assert.Equal(1, run.DefinitionVersion);
        Assert.Equal(WorkflowRunStatus.Suspended, run.Status);

        // Publishing a new topology must not affect the in-flight v1 run.
        harness.Publish(v2);
        run = await harness.SubmitFormAsync(
            run.RunId,
            "intake",
            new { value = "pinned" },
            new ActorContext("system", Array.Empty<string>()));

        Assert.Equal(WorkflowRunStatus.Completed, run.Status);
        Assert.Equal(1, run.DefinitionVersion);
        Assert.NotNull(run.GetStep("v1_step"));
        Assert.Null(run.GetStep("v2_step"));
        Assert.Equal(
            "v1",
            harness.GetStep(run.RunId, "v1_step")
                .Output!.Value.GetProperty("value").GetString());
    }

    [Fact]
    public async Task Canvas_is_preserved_untouched_and_ignored_by_engine()
    {
        const string json = """
            {
              "definitionKey": "canvas-demo",
              "version": 1,
              "execution": {
                "entryNodeId": "intake",
                "nodes": {
                  "intake": { "type": "human.form", "formKey": "f", "formVersion": 1 }
                },
                "edges": []
              },
              "canvas": {
                "viewport": { "x": 12, "y": -4, "zoom": 1.5 },
                "nodes": {
                  "intake": {
                    "position": { "x": 123, "y": 456 },
                    "extra": [1, 2, 3],
                    "label": "leave me alone"
                  }
                }
              }
            }
            """;

        using var harness = new WorkflowTestHarness();
        var definition = harness.PublishJson(json);
        var canvasBefore = definition.Canvas.GetRawText();

        Assert.Equal(
            123,
            definition.Canvas.GetProperty("nodes").GetProperty("intake")
                .GetProperty("position").GetProperty("x").GetInt32());

        var run = await harness.StartRunAsync(
            "canvas-demo",
            new { },
            new ActorContext("system", Array.Empty<string>()));
        run = await harness.SubmitFormAsync(
            run.RunId,
            "intake",
            new { anything = "goes" },
            new ActorContext("system", Array.Empty<string>()));

        Assert.Equal(WorkflowRunStatus.Completed, run.Status);
        Assert.Equal(canvasBefore, run.Definition.Canvas.GetRawText());
        Assert.Equal(
            "leave me alone",
            run.Definition.Canvas.GetProperty("nodes").GetProperty("intake")
                .GetProperty("label").GetString());
    }

    [Fact]
    public async Task Harness_resolves_activity_dependencies_from_configured_services()
    {
        using var harness = new WorkflowTestHarness();
        harness.ConfigureServices(services =>
            services.AddSingleton<ITestPrefix>(new TestPrefix("prefix-")));
        harness.AddActivity<DependencyActivity>();

        var definition = TestWorkflowFactory.Definition(
            new WorkflowExecutionGraph(
                "work",
                new Dictionary<string, WorkflowNode>
                {
                    ["work"] = new WorkflowNode(
                        Type: "activity",
                        ActivityKey: "test.di",
                        InputMap: new Dictionary<string, string>
                        {
                            ["value"] = "input.value"
                        })
                },
                Array.Empty<WorkflowEdge>()),
            key: "di-flow");
        harness.Publish(definition);

        var run = await harness.StartRunAsync(
            "di-flow",
            new { value = "payload" },
            new ActorContext("system", Array.Empty<string>()));

        Assert.Equal(WorkflowRunStatus.Completed, run.Status);
        Assert.Equal(
            "prefix-payload",
            harness.GetStep(run.RunId, "work")
                .Output!.Value.GetProperty("value").GetString());
    }

    [Fact]
    public async Task Activity_input_uses_run_input_when_input_map_is_absent()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<EchoInputActivity>();
        var definition = TestWorkflowFactory.Definition(
            new WorkflowExecutionGraph(
                "work",
                new Dictionary<string, WorkflowNode>
                {
                    ["work"] = TestWorkflowFactory.Activity("test.echo-input")
                },
                Array.Empty<WorkflowEdge>()),
            key: "no-input-map");
        harness.Publish(definition);

        var run = await harness.StartRunAsync(
            "no-input-map",
            new { value = "from-run" },
            new ActorContext("system", Array.Empty<string>()));

        Assert.Equal(WorkflowRunStatus.Completed, run.Status);
        Assert.Equal(
            "from-run",
            harness.GetStep(run.RunId, "work")
                .Output!.Value.GetProperty("value").GetString());
    }

    private static WorkflowDefinitionDocument RetryDefinition(
        string activityKey,
        RetryPolicy retry)
    {
        var node = new WorkflowNode(
            Type: "activity",
            ActivityKey: activityKey,
            InputMap: new Dictionary<string, string>
            {
                ["value"] = "input.value"
            },
            Retry: retry);
        return TestWorkflowFactory.Definition(
            new WorkflowExecutionGraph(
                "work",
                new Dictionary<string, WorkflowNode> { ["work"] = node },
                Array.Empty<WorkflowEdge>()),
            key: "retry-flow");
    }

    private static WorkflowDefinitionDocument VersionedDefinition(
        int version,
        string activityKey)
    {
        var nodes = new Dictionary<string, WorkflowNode>
        {
            ["intake"] = TestWorkflowFactory.HumanForm(
                formKey: "intake",
                formVersion: 1,
                roles: Array.Empty<string>()),
            [$"v{version}_step"] = new WorkflowNode(
                Type: "activity",
                ActivityKey: activityKey,
                InputMap: new Dictionary<string, string>
                {
                    ["value"] = "steps.intake.output.value"
                })
        };
        var edges = new[]
        {
            new WorkflowEdge("intake", $"v{version}_step")
        };
        return TestWorkflowFactory.Definition(
            new WorkflowExecutionGraph("intake", nodes, edges),
            key: "versioned",
            version: version);
    }
}