using System.Text.Json;
using Meridian.Abstractions.Activities;
using Meridian.Engine;
using Meridian.Testing;
using Xunit;

namespace Meridian.Engine.Tests;

public sealed class TransformAndPrefillTests
{
    private static readonly ActorContext Submitter =
        new("sam", new[] { "procurement.analyst" }, "Sam Submitter");

    private static readonly ActorContext Approver =
        new("rita", new[] { "risk.officer" }, "Rita Risk");

    [Fact]
    public async Task Transform_node_shapes_fields_without_mutating_prior_steps()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<EchoInputActivity>();
        harness.Publish(TransformDefinition());

        var run = await harness.StartRunAsync(
            "transform-shape",
            new { },
            Submitter);
        run = await harness.SubmitFormAsync(
            run.RunId,
            "intake",
            new { CompanyName = "  acme widgets  ", CountryCode = "us" },
            Submitter);

        Assert.Equal(WorkflowRunStatus.Completed, run.Status);

        var intake = harness.GetStep(run.RunId, "intake");
        Assert.Equal(
            "{\"companyName\":\"  acme widgets  \",\"countryCode\":\"us\"}",
            intake.Output!.Value.GetRawText());

        var normalize = harness.GetStep(run.RunId, "normalize");
        Assert.Equal(WorkflowStepStatus.Succeeded, normalize.Status);
        Assert.Equal(
            "ACME WIDGETS",
            normalize.Output!.Value.GetProperty("normalizedName").GetString());
        Assert.Equal(
            "US-12",
            normalize.Output!.Value.GetProperty("tag").GetString());

        var consume = harness.GetStep(run.RunId, "consume");
        Assert.Equal(
            "ACME WIDGETS",
            consume.Input!.Value.GetProperty("value").GetString());
        Assert.Equal(
            "ACME WIDGETS",
            consume.Output!.Value.GetProperty("value").GetString());

        var audit = harness.GetAuditEvents(run.RunId);
        Assert.Contains(
            audit,
            auditEvent =>
                auditEvent.EventType == WorkflowAuditEventTypes.ExpressionEvaluated &&
                auditEvent.Payload.GetProperty("nodeId").GetString() == "normalize" &&
                auditEvent.Payload.GetProperty("kind").GetString() == "transform");
        Assert.Contains(
            audit,
            auditEvent =>
                auditEvent.EventType == WorkflowAuditEventTypes.StepSucceeded &&
                auditEvent.Payload.GetProperty("nodeId").GetString() == "normalize");
    }

    [Fact]
    public async Task Transform_node_enforces_jint_sandbox_limits()
    {
        using var harness = new WorkflowTestHarness();
        var nodes = new Dictionary<string, WorkflowNode>(StringComparer.Ordinal)
        {
            ["loop"] = new WorkflowNode(
                Type: "transform",
                OutputMap: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["x"] = "(function () { while (true) { } })()"
                })
        };
        harness.Publish(TestWorkflowFactory.Definition(
            new WorkflowExecutionGraph(
                "loop",
                nodes,
                Array.Empty<WorkflowEdge>()),
            key: "transform-loop"));

        var run = await harness.StartRunAsync(
            "transform-loop",
            new { },
            Submitter);

        Assert.Equal(WorkflowRunStatus.Failed, run.Status);
        var step = harness.GetStep(run.RunId, "loop");
        Assert.Equal(WorkflowStepStatus.Failed, step.Status);
        Assert.False(string.IsNullOrWhiteSpace(step.ErrorMessage));
        Assert.Contains(
            harness.GetAuditEvents(run.RunId),
            auditEvent =>
                auditEvent.EventType == WorkflowAuditEventTypes.StepFailed &&
                auditEvent.Payload.GetProperty("nodeId").GetString() == "loop");
    }

    [Fact]
    public void DagValidator_rejects_invalid_transform_and_prefill_maps()
    {
        var emptyTransform = new WorkflowExecutionGraph(
            "shape",
            new Dictionary<string, WorkflowNode>(StringComparer.Ordinal)
            {
                ["shape"] = new WorkflowNode(Type: "transform")
            },
            Array.Empty<WorkflowEdge>());
        var emptyResult = WorkflowDagValidator.Validate(emptyTransform);
        Assert.False(emptyResult.IsValid);
        Assert.Contains(
            emptyResult,
            error => error.Contains("outputMap", StringComparison.Ordinal));

        var blankExpression = new WorkflowExecutionGraph(
            "shape",
            new Dictionary<string, WorkflowNode>(StringComparer.Ordinal)
            {
                ["shape"] = new WorkflowNode(
                    Type: "transform",
                    OutputMap: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["name"] = "  "
                    })
            },
            Array.Empty<WorkflowEdge>());
        var blankExpressionResult =
            WorkflowDagValidator.Validate(blankExpression);
        Assert.False(blankExpressionResult.IsValid);
        Assert.Contains(
            blankExpressionResult,
            error => error.Contains("outputMap", StringComparison.Ordinal));

        var blankPrefill = new WorkflowExecutionGraph(
            "approval",
            new Dictionary<string, WorkflowNode>(StringComparer.Ordinal)
            {
                ["approval"] = new WorkflowNode(
                    Type: "human.form",
                    FormKey: "approval",
                    FormVersion: 1,
                    InputMap: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["legalName"] = " "
                    })
            },
            Array.Empty<WorkflowEdge>());
        var blankPrefillResult = WorkflowDagValidator.Validate(blankPrefill);
        Assert.False(blankPrefillResult.IsValid);
        Assert.Contains(
            blankPrefillResult,
            error => error.Contains("inputMap", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HumanForm_inputMap_prefills_step_input_from_upstream_transform()
    {
        using var harness = new WorkflowTestHarness();
        var nodes = new Dictionary<string, WorkflowNode>(StringComparer.Ordinal)
        {
            ["intake"] = new WorkflowNode(
                Type: "human.form",
                FormKey: "intake",
                FormVersion: 1),
            ["normalize"] = new WorkflowNode(
                Type: "transform",
                OutputMap: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["normalizedName"] =
                        "steps.intake.output.companyName.trim().toUpperCase()"
                }),
            ["approval"] = new WorkflowNode(
                Type: "human.form",
                FormKey: "approval",
                FormVersion: 1,
                AssigneeRoles: new[] { "risk.officer" },
                InputMap: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["legalNameSummary"] =
                        "steps.normalize.output.normalizedName"
                })
        };
        var edges = new[]
        {
            new WorkflowEdge("intake", "normalize"),
            new WorkflowEdge("normalize", "approval")
        };
        harness.Publish(TestWorkflowFactory.Definition(
            new WorkflowExecutionGraph("intake", nodes, edges),
            key: "prefill-flow"));

        var run = await harness.StartRunAsync(
            "prefill-flow",
            new { },
            Submitter);
        run = await harness.SubmitFormAsync(
            run.RunId,
            "intake",
            new { CompanyName = "  acme widgets  ", CountryCode = "us" },
            Submitter);

        Assert.Equal(WorkflowRunStatus.Suspended, run.Status);
        Assert.Equal("approval", run.CurrentNodeId);
        var approval = harness.GetStep(run.RunId, "approval");
        Assert.Equal(WorkflowStepStatus.Suspended, approval.Status);
        Assert.Equal(
            "ACME WIDGETS",
            approval.Input!.Value.GetProperty("legalNameSummary").GetString());
        var inputBeforeResume = approval.Input.Value.GetRawText();

        Assert.Contains(
            harness.GetAuditEvents(run.RunId),
            auditEvent =>
                auditEvent.EventType == WorkflowAuditEventTypes.ExpressionEvaluated &&
                auditEvent.Payload.GetProperty("nodeId").GetString() == "approval" &&
                auditEvent.Payload.GetProperty("kind").GetString() == "prefillInputMap");

        run = await harness.SubmitFormAsync(
            run.RunId,
            "approval",
            new { LegalNameSummary = "ACME WIDGETS", Decision = "approved" },
            Approver);

        Assert.Equal(WorkflowRunStatus.Completed, run.Status);
        var resumed = harness.GetStep(run.RunId, "approval");
        Assert.Equal(inputBeforeResume, resumed.Input!.Value.GetRawText());
        Assert.Equal(
            "approved",
            resumed.Output!.Value.GetProperty("decision").GetString());
    }

    private static WorkflowDefinitionDocument TransformDefinition()
    {
        var nodes = new Dictionary<string, WorkflowNode>(StringComparer.Ordinal)
        {
            ["intake"] = new WorkflowNode(
                Type: "human.form",
                FormKey: "intake",
                FormVersion: 1),
            ["normalize"] = new WorkflowNode(
                Type: "transform",
                OutputMap: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["normalizedName"] =
                        "steps.intake.output.companyName.trim().toUpperCase()",
                    ["tag"] =
                        "steps.intake.output.countryCode.toUpperCase() + '-' + " +
                        "steps.intake.output.companyName.trim().length"
                }),
            ["consume"] = new WorkflowNode(
                Type: "activity",
                ActivityKey: "test.echo-input",
                InputMap: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["value"] = "steps.normalize.output.normalizedName"
                })
        };
        var edges = new[]
        {
            new WorkflowEdge("intake", "normalize"),
            new WorkflowEdge("normalize", "consume")
        };
        return TestWorkflowFactory.Definition(
            new WorkflowExecutionGraph("intake", nodes, edges),
            key: "transform-shape");
    }
}