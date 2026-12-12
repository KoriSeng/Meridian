using Meridian.Engine;
using Xunit;

namespace Meridian.Engine.Tests;

public sealed class WorkflowDagValidatorTests
{
    [Fact]
    public void Validate_accepts_a_valid_linear_dag()
    {
        var graph = new WorkflowExecutionGraph(
            "a",
            new Dictionary<string, WorkflowNode>
            {
                ["a"] = TestWorkflowFactory.Activity(),
                ["b"] = TestWorkflowFactory.Activity(),
                ["c"] = TestWorkflowFactory.HumanForm()
            },
            new[]
            {
                new WorkflowEdge("a", "b"),
                new WorkflowEdge("b", "c", "steps.b.output.riskScore >= 70")
            });

        var result = WorkflowDagValidator.Validate(TestWorkflowFactory.Definition(graph));

        Assert.True(result.IsValid, result.ToString());
        Assert.Empty(result);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validate_accepts_converging_branches()
    {
        var graph = new WorkflowExecutionGraph(
            "start",
            new Dictionary<string, WorkflowNode>
            {
                ["start"] = TestWorkflowFactory.Activity(),
                ["left"] = TestWorkflowFactory.Activity(),
                ["right"] = TestWorkflowFactory.Activity(),
                ["join"] = TestWorkflowFactory.HumanForm()
            },
            new[]
            {
                new WorkflowEdge("start", "left"),
                new WorkflowEdge("start", "right"),
                new WorkflowEdge("left", "join"),
                new WorkflowEdge("right", "join")
            });

        var result = WorkflowDagValidator.Validate(graph);

        Assert.True(result.IsValid, result.ToString());
    }

    [Fact]
    public void Validate_rejects_a_direct_self_cycle()
    {
        var graph = new WorkflowExecutionGraph(
            "a",
            new Dictionary<string, WorkflowNode>
            {
                ["a"] = TestWorkflowFactory.Activity()
            },
            new[] { new WorkflowEdge("a", "a") });

        var result = WorkflowDagValidator.Validate(graph);

        Assert.False(result.IsValid);
        Assert.Contains(result, error => error.Contains("cycle", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_rejects_an_indirect_cycle()
    {
        var graph = new WorkflowExecutionGraph(
            "a",
            new Dictionary<string, WorkflowNode>
            {
                ["a"] = TestWorkflowFactory.Activity(),
                ["b"] = TestWorkflowFactory.Activity(),
                ["c"] = TestWorkflowFactory.Activity()
            },
            new[]
            {
                new WorkflowEdge("a", "b"),
                new WorkflowEdge("b", "c"),
                new WorkflowEdge("c", "a")
            });

        var result = WorkflowDagValidator.Validate(graph);

        Assert.False(result.IsValid);
        Assert.Contains(result, error => error.Contains("cycle", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_rejects_unreachable_nodes()
    {
        var graph = new WorkflowExecutionGraph(
            "a",
            new Dictionary<string, WorkflowNode>
            {
                ["a"] = TestWorkflowFactory.Activity(),
                ["b"] = TestWorkflowFactory.Activity(),
                ["orphan"] = TestWorkflowFactory.Activity()
            },
            new[] { new WorkflowEdge("a", "b") });

        var result = WorkflowDagValidator.Validate(graph);

        Assert.False(result.IsValid);
        Assert.Contains(result, error => error.Contains("orphan", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_rejects_empty_or_missing_entry_node()
    {
        var graph = new WorkflowExecutionGraph(
            "",
            new Dictionary<string, WorkflowNode>
            {
                ["a"] = TestWorkflowFactory.Activity()
            },
            Array.Empty<WorkflowEdge>());

        var emptyEntry = WorkflowDagValidator.Validate(graph);
        Assert.False(emptyEntry.IsValid);
        Assert.Contains(emptyEntry, error => error.Contains("entryNodeId", StringComparison.Ordinal));

        var missingGraph = graph with { EntryNodeId = "does-not-exist" };
        var missingEntry = WorkflowDagValidator.Validate(missingGraph);
        Assert.False(missingEntry.IsValid);
        Assert.Contains(missingEntry, error => error.Contains("does-not-exist", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_rejects_missing_edge_endpoints()
    {
        var graph = new WorkflowExecutionGraph(
            "a",
            new Dictionary<string, WorkflowNode>
            {
                ["a"] = TestWorkflowFactory.Activity()
            },
            new[] { new WorkflowEdge("a", "ghost") });

        var result = WorkflowDagValidator.Validate(graph);

        Assert.False(result.IsValid);
        Assert.Contains(result, error => error.Contains("ghost", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_rejects_invalid_human_form_configuration()
    {
        var graph = new WorkflowExecutionGraph(
            "form",
            new Dictionary<string, WorkflowNode>
            {
                ["form"] = new WorkflowNode(
                    Type: "human.form",
                    FormKey: null,
                    FormVersion: 0)
            },
            Array.Empty<WorkflowEdge>());

        var result = WorkflowDagValidator.Validate(graph);

        Assert.False(result.IsValid);
        Assert.Contains(result, error => error.Contains("formKey", StringComparison.Ordinal));
        Assert.Contains(result, error => error.Contains("formVersion", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_rejects_invalid_activity_configuration()
    {
        var graph = new WorkflowExecutionGraph(
            "activity",
            new Dictionary<string, WorkflowNode>
            {
                ["activity"] = new WorkflowNode(
                    Type: "activity",
                    ActivityKey: " ",
                    Retry: new RetryPolicy(MaxAttempts: 0, BackoffSeconds: -1))
            },
            Array.Empty<WorkflowEdge>());

        var result = WorkflowDagValidator.Validate(graph);

        Assert.False(result.IsValid);
        Assert.Contains(result, error => error.Contains("activityKey", StringComparison.Ordinal));
        Assert.Contains(result, error => error.Contains("maxAttempts", StringComparison.Ordinal));
        Assert.Contains(result, error => error.Contains("backoffSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_rejects_unknown_node_types()
    {
        var graph = new WorkflowExecutionGraph(
            "mystery",
            new Dictionary<string, WorkflowNode>
            {
                ["mystery"] = new WorkflowNode(Type: "timer")
            },
            Array.Empty<WorkflowEdge>());

        var result = WorkflowDagValidator.Validate(graph);

        Assert.False(result.IsValid);
        Assert.Contains(result, error => error.Contains("timer", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_supports_both_static_and_instance_usage()
    {
        var graph = new WorkflowExecutionGraph(
            "a",
            new Dictionary<string, WorkflowNode>
            {
                ["a"] = TestWorkflowFactory.Activity()
            },
            Array.Empty<WorkflowEdge>());

        var validator = new WorkflowDagValidator();

        Assert.True(validator.Validate(graph).IsValid);
        Assert.True(validator.Validate(TestWorkflowFactory.Definition(graph)).IsValid);
        validator.EnsureValid(graph);
        Assert.True(WorkflowDagValidator.Validate(graph).IsValid);
        WorkflowDagValidator.EnsureValid(graph);
    }

    [Fact]
    public void EnsureValid_throws_with_all_errors()
    {
        var graph = new WorkflowExecutionGraph(
            "missing",
            new Dictionary<string, WorkflowNode>
            {
                ["a"] = TestWorkflowFactory.Activity(),
                ["b"] = TestWorkflowFactory.Activity()
            },
            new[] { new WorkflowEdge("a", "nowhere") });

        var exception = Assert.Throws<WorkflowValidationException>(
            () => WorkflowDagValidator.EnsureValid(graph));

        Assert.NotEmpty(exception.Errors);
        Assert.Contains("invalid", exception.Message, StringComparison.OrdinalIgnoreCase);
    }
}