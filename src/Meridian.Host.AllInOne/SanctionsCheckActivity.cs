using Meridian.Abstractions.Activities;

namespace Meridian.Host.AllInOne;

public sealed record SanctionsCheckInput(string LegalName, string CountryCode);

public sealed record SanctionsCheckOutput(int RiskScore, string ProviderRef);

/// <summary>
/// Sample activity used by the vendor-onboarding workflow. It is intentionally
/// deterministic so integration tests can exercise both low- and high-risk
/// branches without an external provider.
/// </summary>
[ActivityMetadata(
    Key = "compliance.sanctions-screen",
    DisplayName = "Sanctions Screening",
    Category = "Compliance")]
public sealed class SanctionsCheckActivity
    : WorkflowActivity<SanctionsCheckInput, SanctionsCheckOutput>
{
    public override Task<ActivityResult<SanctionsCheckOutput>> ExecuteAsync(
        SanctionsCheckInput input,
        ActivityContext context,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(context);

        var legalName = input.LegalName ?? string.Empty;
        if (legalName.Contains("RateLimit", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(
                ActivityResult<SanctionsCheckOutput>.RetryAfter(
                    TimeSpan.FromSeconds(1),
                    "Sanctions provider rate limit."));
        }

        var riskScore = legalName.Contains(
            "High Risk",
            StringComparison.OrdinalIgnoreCase)
            ? 85
            : 15;

        return Task.FromResult(
            ActivityResult<SanctionsCheckOutput>.Succeeded(
                new SanctionsCheckOutput(
                    riskScore,
                    $"sanctions-{Guid.NewGuid():N}")));
    }
}