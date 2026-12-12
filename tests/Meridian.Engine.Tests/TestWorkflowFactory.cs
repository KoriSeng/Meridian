using System.Text.Json;
using Meridian.Engine;

namespace Meridian.Engine.Tests;

internal static class TestWorkflowFactory
{
    public static JsonElement Json(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    public static WorkflowDefinitionDocument Definition(
        WorkflowExecutionGraph graph,
        string key = "test-workflow",
        int version = 1)
        => new(key, version, graph, Json("{}"));

    public static WorkflowNode HumanForm(
        string formKey = "test-form",
        int? formVersion = 1,
        IReadOnlyList<string>? roles = null) =>
        new(
            Type: "human.form",
            FormKey: formKey,
            FormVersion: formVersion,
            AssigneeRoles: roles!);

    public static WorkflowNode Activity(
        string activityKey = "test.risk",
        IReadOnlyDictionary<string, string>? inputMap = null,
        RetryPolicy? retry = null) =>
        new(
            Type: "activity",
            ActivityKey: activityKey,
            InputMap: inputMap!,
            Retry: retry);

    public static WorkflowDefinitionDocument VendorOnboarding(
        int version = 1,
        JsonElement? canvas = null)
    {
        var nodes = new Dictionary<string, WorkflowNode>(StringComparer.Ordinal)
        {
            ["intake_form"] = HumanForm(
                formKey: "vendor-profile",
                formVersion: 1,
                roles: new[] { "procurement.analyst" }),
            ["sanctions_check"] = Activity(
                activityKey: "test.risk",
                inputMap: new Dictionary<string, string>
                {
                    ["companyName"] = "steps.intake_form.output.companyName",
                    ["countryCode"] = "steps.intake_form.output.countryCode"
                },
                retry: new RetryPolicy(MaxAttempts: 3, BackoffSeconds: 5)),
            ["exec_approval"] = HumanForm(
                formKey: "risk-signoff",
                formVersion: 1,
                roles: new[] { "risk.officer" })
        };

        var edges = new[]
        {
            new WorkflowEdge("intake_form", "sanctions_check"),
            new WorkflowEdge(
                "sanctions_check",
                "exec_approval",
                "steps.sanctions_check.output.riskScore >= 70")
        };

        return new WorkflowDefinitionDocument(
            "vendor-onboarding",
            version,
            new WorkflowExecutionGraph("intake_form", nodes, edges),
            canvas ?? Json("{}"));
    }
}