using System.Text.Json;
using Meridian.Abstractions.Activities;
using Meridian.Engine;
using Xunit;

namespace Meridian.Engine.Tests;

public sealed class SandboxedExpressionEvaluatorTests
{
    private static readonly Guid TenantId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly SandboxedExpressionEvaluator _evaluator = new();

    [Fact]
    public void EvaluateCondition_handles_true_and_false_conditions()
    {
        var context = CreateContext(
            steps: """
                {
                  "sanctions": { "output": { "riskScore": 85 } },
                  "intake_form": { "output": { "companyName": "Acme" } }
                }
                """);

        Assert.True(_evaluator.EvaluateCondition(
            "steps.sanctions.output.riskScore >= 70", context));
        Assert.False(_evaluator.EvaluateCondition(
            "steps.sanctions.output.riskScore < 70", context));
        Assert.True(_evaluator.EvaluateCondition(
            "steps.intake_form.output.companyName === 'Acme'", context));
    }

    [Fact]
    public void EvaluateCondition_exposes_input_actor_and_tenant()
    {
        var context = CreateContext(
            input: """{ "countryCode": "US" }""",
            steps: "{}");

        Assert.True(_evaluator.EvaluateCondition("input.countryCode === 'US'", context));
        Assert.True(_evaluator.EvaluateCondition(
            "actor.subject === 'alice' && actor.roles[1] === 'risk.officer'", context));
        Assert.True(_evaluator.EvaluateCondition(
            $"tenant === '{TenantId}'", context));
    }

    [Fact]
    public void EvaluateCondition_requires_a_boolean_result()
    {
        var context = CreateContext(
            steps: """
                { "sanctions": { "output": { "riskScore": 85 } } }
                """);

        var exception = Assert.Throws<ExpressionEvaluationException>(
            () => _evaluator.EvaluateCondition(
                "steps.sanctions.output.riskScore", context));

        Assert.Equal("type", exception.Reason);
    }

    [Fact]
    public void EvaluateInputMap_builds_a_json_object_from_expressions()
    {
        var context = CreateContext(
            input: """{ "countryCode": "GB" }""",
            steps: """
                {
                  "intake_form": {
                    "output": {
                      "companyName": "High Risk Ltd",
                      "riskScore": 85
                    }
                  }
                }
                """);

        var inputMap = new Dictionary<string, string>
        {
            ["legalName"] = "steps.intake_form.output.companyName",
            ["countryCode"] = "input.countryCode",
            ["risk"] = "({ score: steps.intake_form.output.riskScore, band: 'high' })",
            ["flags"] = "[1, 2, 3]",
            ["approved"] = "steps.intake_form.output.riskScore < 70"
        };

        var result = _evaluator.EvaluateInputMap(inputMap, context);

        Assert.Equal("High Risk Ltd", result.GetProperty("legalName").GetString());
        Assert.Equal("GB", result.GetProperty("countryCode").GetString());
        Assert.Equal(85, result.GetProperty("risk").GetProperty("score").GetInt32());
        Assert.Equal("high", result.GetProperty("risk").GetProperty("band").GetString());
        Assert.Equal(3, result.GetProperty("flags").GetArrayLength());
        Assert.False(result.GetProperty("approved").GetBoolean());
    }

    [Fact]
    public void Infinite_loop_hits_timeout_limit()
    {
        var evaluator = new SandboxedExpressionEvaluator(
            maxStatements: int.MaxValue,
            memoryLimit: 1_000_000_000,
            timeout: TimeSpan.FromMilliseconds(25));
        var context = CreateContext(steps: "{}");

        var exception = Assert.Throws<ExpressionEvaluationException>(
            () => evaluator.EvaluateCondition("while (true) { }", context));

        Assert.True(
            exception.Reason == "timeout",
            $"Reason={exception.Reason}; Message={exception.Message}; Inner={exception.InnerException}");
    }

    [Fact]
    public void Large_allocation_hits_memory_limit()
    {
        var evaluator = new SandboxedExpressionEvaluator(
            maxStatements: int.MaxValue,
            memoryLimit: 4_000_000,
            timeout: TimeSpan.FromSeconds(5));
        var context = CreateContext(steps: "{}");

        var exception = Assert.Throws<ExpressionEvaluationException>(
            () => evaluator.EvaluateCondition(
                "new Array(2000000).fill('aaaaaaaa').length > 0", context));

        Assert.Equal("memory", exception.Reason);
    }

    [Fact]
    public void Default_evaluator_enforces_memory_limit()
    {
        var context = CreateContext(steps: "{}");

        var exception = Assert.Throws<ExpressionEvaluationException>(
            () => _evaluator.EvaluateCondition(
                "new Array(2000000).fill('aaaaaaaa').length > 0", context));

        Assert.Equal("memory", exception.Reason);
    }

    [Fact]
    public void Statement_limit_stops_long_running_scripts()
    {
        var context = CreateContext(steps: "{}");

        var exception = Assert.Throws<ExpressionEvaluationException>(
            () => _evaluator.EvaluateCondition(
                "var total = 0; for (var i = 0; i < 10000; i++) { total += i; } total > 0",
                context));

        Assert.True(
            exception.Reason == "statement_limit",
            $"Reason={exception.Reason}; Message={exception.Message}; Inner={exception.InnerException}");
    }

    [Theory]
    [InlineData("System.IO.File.ReadAllText('C:/temp/x')", "System")]
    [InlineData("importNamespace('System')", "importNamespace")]
    [InlineData("Packages.java.lang.System.exit(0)", "Packages")]
    [InlineData("clr.System.IO.File.ReadAllText('C:/temp/x')", "clr")]
    public void Clr_interop_escape_attempts_fail(string expression, string token)
    {
        var context = CreateContext(steps: "{}");

        var exception = Assert.Throws<ExpressionEvaluationException>(
            () => _evaluator.EvaluateCondition(expression, context));

        Assert.Contains(token, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void String_compilation_is_disabled()
    {
        var context = CreateContext(steps: "{}");

        var exception = Assert.Throws<ExpressionEvaluationException>(
            () => _evaluator.EvaluateCondition(
                "this.constructor.constructor('return 1')() === 1", context));

        Assert.NotNull(exception);
    }

    [Fact]
    public void Context_is_recursively_frozen_and_cannot_be_mutated()
    {
        var context = CreateContext(
            input: """{ "nested": { "value": 1 } }""",
            steps: """
                { "intake": { "output": { "x": 1, "nested": { "y": 2 } } } }
                """);

        Assert.True(_evaluator.EvaluateCondition(
            "Object.isFrozen(input) && Object.isFrozen(input.nested) && " +
            "Object.isFrozen(steps) && Object.isFrozen(steps.intake) && " +
            "Object.isFrozen(steps.intake.output) && " +
            "Object.isFrozen(steps.intake.output.nested) && " +
            "Object.isFrozen(actor) && Object.isFrozen(actor.roles) && " +
            "Object.isFrozen(tenant)", context));

        var mutation = Assert.Throws<ExpressionEvaluationException>(
            () => _evaluator.EvaluateCondition(
                "steps.intake.output.x = 999", context));
        Assert.NotNull(mutation);

        // A fresh evaluation sees the original, untouched value.
        Assert.True(_evaluator.EvaluateCondition(
            "steps.intake.output.x === 1", context));
        Assert.False(_evaluator.EvaluateCondition(
            "steps.intake.output.x === 999", context));
    }

    [Fact]
    public void Mutating_actor_or_input_in_strict_mode_fails()
    {
        var context = CreateContext(
            input: """{ "value": 1 }""",
            steps: "{}");

        Assert.Throws<ExpressionEvaluationException>(
            () => _evaluator.EvaluateCondition("actor.subject = 'mallory'", context));
        Assert.Throws<ExpressionEvaluationException>(
            () => _evaluator.EvaluateCondition("input.value = 2", context));
    }

    private static ExpressionContext CreateContext(
        string input = "{}",
        string steps = "{}")
    {
        var stepsElement = JsonDocument.Parse(steps).RootElement;
        var stepDictionary = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in stepsElement.EnumerateObject())
        {
            stepDictionary[property.Name] = property.Value.Clone();
        }

        return new ExpressionContext(
            JsonDocument.Parse(input).RootElement.Clone(),
            stepDictionary,
            new ActorContext(
                "alice",
                new[] { "procurement.analyst", "risk.officer" },
                "Alice"),
            TenantId);
    }
}