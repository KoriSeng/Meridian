using Meridian.Abstractions.Activities;

namespace Meridian.Engine.Tests;

public sealed record SanctionsInput(string LegalName, string CountryCode);

public sealed record SanctionsOutput(int RiskScore, string ProviderRef);

[ActivityMetadata(
    Key = "compliance.sanctions-screen",
    DisplayName = "Sanctions Screening",
    Category = "Compliance")]
public sealed class SanctionsCheckActivity
    : WorkflowActivity<SanctionsInput, SanctionsOutput>
{
    public override Task<ActivityResult<SanctionsOutput>> ExecuteAsync(
        SanctionsInput input,
        ActivityContext context,
        CancellationToken ct)
    {
        var highRisk = input.LegalName.Contains("High Risk", StringComparison.OrdinalIgnoreCase);
        return Task.FromResult(
            ActivityResult<SanctionsOutput>.Succeeded(
                new SanctionsOutput(
                    highRisk ? 85 : 20,
                    $"ref-{context.StepIdempotencyKey}")));
    }
}

public sealed record RiskInput(string CompanyName, string CountryCode);

public sealed record RiskOutput(int RiskScore, string ProviderRef);

[ActivityMetadata(
    Key = "test.risk",
    DisplayName = "Risk Check",
    Category = "Testing")]
public sealed class RiskCheckActivity : WorkflowActivity<RiskInput, RiskOutput>
{
    public override Task<ActivityResult<RiskOutput>> ExecuteAsync(
        RiskInput input,
        ActivityContext context,
        CancellationToken ct)
    {
        var score = input.CompanyName.Contains("High Risk", StringComparison.OrdinalIgnoreCase)
            ? 85
            : 20;
        return Task.FromResult(
            ActivityResult<RiskOutput>.Succeeded(
                new RiskOutput(score, $"risk-{context.Attempt}")));
    }
}

public sealed record RetryInput(string Value);

public sealed record RetryOutput(string Value, int Attempt);

public interface ITestPrefix
{
    string Value { get; }
}

public sealed record TestPrefix(string Value) : ITestPrefix;

[ActivityMetadata(
    Key = "test.di",
    DisplayName = "Dependency Activity")]
public sealed class DependencyActivity : WorkflowActivity<RetryInput, RetryOutput>
{
    private readonly ITestPrefix _prefix;

    public DependencyActivity(ITestPrefix prefix)
    {
        _prefix = prefix;
    }

    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct) =>
        Task.FromResult(
            ActivityResult<RetryOutput>.Succeeded(
                new RetryOutput(_prefix.Value + input.Value, context.Attempt)));
}

[ActivityMetadata(
    Key = "test.echo-input",
    DisplayName = "Echo Input")]
public sealed class EchoInputActivity : WorkflowActivity<RetryInput, RetryOutput>
{
    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct) =>
        Task.FromResult(
            ActivityResult<RetryOutput>.Succeeded(
                new RetryOutput(input.Value, context.Attempt)));
}

[ActivityMetadata(
    Key = "test.retry-then-succeed",
    DisplayName = "Retry Then Succeed")]
public sealed class RetryThenSucceedActivity : WorkflowActivity<RetryInput, RetryOutput>
{
    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct)
    {
        if (context.Attempt < 3)
        {
            return Task.FromResult(
                ActivityResult<RetryOutput>.RetryAfter(
                    TimeSpan.FromSeconds(2),
                    "transient"));
        }

        return Task.FromResult(
            ActivityResult<RetryOutput>.Succeeded(
                new RetryOutput(input.Value, context.Attempt)));
    }
}

[ActivityMetadata(
    Key = "test.always-retry",
    DisplayName = "Always Retry")]
public sealed class AlwaysRetryActivity : WorkflowActivity<RetryInput, RetryOutput>
{
    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct) =>
        Task.FromResult(
            ActivityResult<RetryOutput>.RetryAfter(
                TimeSpan.FromSeconds(2),
                "still transient"));
}

[ActivityMetadata(
    Key = "test.fail",
    DisplayName = "Fail")]
public sealed class FailingActivity : WorkflowActivity<RetryInput, RetryOutput>
{
    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct) =>
        Task.FromResult(
            ActivityResult<RetryOutput>.Fail("provider rejected the request"));
}

[ActivityMetadata(
    Key = "test.throw",
    DisplayName = "Throw")]
public sealed class ThrowingActivity : WorkflowActivity<RetryInput, RetryOutput>
{
    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct) =>
        throw new InvalidOperationException("transient infrastructure failure");
}

[ActivityMetadata(
    Key = "test.v1",
    DisplayName = "Version 1 Activity")]
public sealed class VersionOneActivity : WorkflowActivity<RetryInput, RetryOutput>
{
    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct) =>
        Task.FromResult(
            ActivityResult<RetryOutput>.Succeeded(new RetryOutput("v1", 1)));
}

[ActivityMetadata(
    Key = "test.v2",
    DisplayName = "Version 2 Activity")]
public sealed class VersionTwoActivity : WorkflowActivity<RetryInput, RetryOutput>
{
    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct) =>
        Task.FromResult(
            ActivityResult<RetryOutput>.Succeeded(new RetryOutput("v2", 1)));
}

public sealed record SchemaInput(
    string CompanyName,
    int EmployeeCount,
    SchemaAddress? Address);

public sealed record SchemaAddress(string Line1, string? PostalCode);

public sealed record SchemaOutput(bool Approved, string? Reason);

[ActivityMetadata(
    Key = "test.schema",
    DisplayName = "Schema Activity")]
public sealed class SchemaActivity : WorkflowActivity<SchemaInput, SchemaOutput>
{
    public override Task<ActivityResult<SchemaOutput>> ExecuteAsync(
        SchemaInput input,
        ActivityContext context,
        CancellationToken ct) =>
        Task.FromResult(
            ActivityResult<SchemaOutput>.Succeeded(new SchemaOutput(true, null)));
}

public sealed class MissingMetadataActivity : WorkflowActivity<RetryInput, RetryOutput>
{
    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct) =>
        Task.FromResult(
            ActivityResult<RetryOutput>.Succeeded(new RetryOutput("x", 1)));
}

[ActivityMetadata(Key = "test.duplicate", DisplayName = "Duplicate A")]
public sealed class DuplicateActivityA : WorkflowActivity<RetryInput, RetryOutput>
{
    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct) =>
        Task.FromResult(
            ActivityResult<RetryOutput>.Succeeded(new RetryOutput("a", 1)));
}

[ActivityMetadata(Key = "test.duplicate", DisplayName = "Duplicate B")]
public sealed class DuplicateActivityB : WorkflowActivity<RetryInput, RetryOutput>
{
    public override Task<ActivityResult<RetryOutput>> ExecuteAsync(
        RetryInput input,
        ActivityContext context,
        CancellationToken ct) =>
        Task.FromResult(
            ActivityResult<RetryOutput>.Succeeded(new RetryOutput("b", 1)));
}