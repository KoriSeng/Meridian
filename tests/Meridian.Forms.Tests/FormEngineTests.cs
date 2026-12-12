using System.Text.Json;
using Meridian.Forms;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meridian.Forms.Tests;

public sealed class FormEngineTests
{
    private readonly FormEngine _engine = new();

    [Fact]
    public void ProcessSubmission_SanitizesBeforeValidation()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "internalRiskOverride": "not-an-integer"
        }
        """);

        var result = _engine.ProcessSubmission(
            FormFixtures.VendorProfile(),
            payload,
            TestActors.Analyst);

        Assert.True(result.IsValid);
        Assert.Null(result.Problem);
        Assert.Equal(new[] { "/internalRiskOverride" }, result.StrippedPaths);
        Assert.False(result.Data.TryGetProperty("internalRiskOverride", out _));
    }

    [Fact]
    public void ProcessSubmission_WriteProtectedRequiredField_IsStrippedThenValidationFails()
    {
        var schema = TestJson.Parse("""
        {
          "type": "object",
          "properties": {
            "title": { "type": "string" },
            "riskNotes": {
              "type": "string",
              "x-write-roles": [ "risk.officer" ]
            }
          },
          "required": [ "title", "riskNotes" ]
        }
        """);
        var form = new FormDefinition(
            "risk-form",
            1,
            schema,
            TestJson.Parse("""{ "layout": "opaque" }"""));
        var payload = TestJson.Parse("""
        {
          "title": "Vendor",
          "riskNotes": "risk-only"
        }
        """);

        var analystResult = _engine.ProcessSubmission(form, payload, TestActors.Analyst);

        Assert.False(analystResult.IsValid);
        Assert.Equal(new[] { "/riskNotes" }, analystResult.StrippedPaths);
        Assert.False(analystResult.Data.TryGetProperty("riskNotes", out _));
        Assert.True(analystResult.Problem!.Errors.ContainsKey("/"));
        Assert.Contains(
            analystResult.Problem.Errors["/"],
            message => message.Contains("riskNotes", StringComparison.Ordinal));

        var riskResult = _engine.ProcessSubmission(
            form,
            payload,
            TestActors.RiskOfficer);

        Assert.True(riskResult.IsValid);
        Assert.Empty(riskResult.StrippedPaths);
        Assert.Equal(
            "risk-only",
            riskResult.Data.GetProperty("riskNotes").GetString());
    }

    [Fact]
    public void ProcessSubmission_ReturnsSanitizedDataAndValidationTogether()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "A",
          "countryCode": "USA",
          "injected": true
        }
        """);

        var result = _engine.ProcessSubmission(
            FormFixtures.VendorProfile(),
            payload,
            TestActors.Analyst);

        Assert.False(result.IsValid);
        Assert.Equal(new[] { "/injected" }, result.StrippedPaths);
        Assert.Same(result.Sanitized, result.SanitizedPayload);
        Assert.Same(result.Validation, result.ValidationResult);
        Assert.Equal(result.ValidationResult.Problem, result.Problem);
        Assert.Contains("/companyName", result.Problem!.Errors.Keys);
        Assert.Contains("/countryCode", result.Problem.Errors.Keys);
    }

    [Fact]
    public void RedactForRead_AppliesRoleBasedRedaction()
    {
        var stored = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "internalRiskOverride": 3,
          "riskNotes": "risk"
        }
        """);

        var result = _engine.RedactForRead(
            FormFixtures.VendorProfile(),
            stored,
            TestActors.Analyst);

        Assert.Equal(
            FormPayloadRedactor.RedactedSentinel,
            result.GetProperty("internalRiskOverride").GetString());
        Assert.Equal(
            FormPayloadRedactor.RedactedSentinel,
            result.GetProperty("riskNotes").GetString());
        Assert.Equal("Acme", result.GetProperty("companyName").GetString());
    }

    [Fact]
    public void FormEngine_LeavesOpaqueUiSchemaAndInputsUntouched()
    {
        var uiSchema = TestJson.Parse("\"not even an object\"");
        var form = new FormDefinition(
            "vendor-profile",
            1,
            TestJson.Parse(FormFixtures.VendorProfileSchema),
            uiSchema);
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "internalRiskOverride": 1,
          "injected": true
        }
        """);
        var payloadBefore = TestJson.Compact(payload);
        var uiBefore = TestJson.Compact(uiSchema);
        var schemaBefore = TestJson.Compact(form.JsonSchema);

        _ = _engine.ProcessSubmission(form, payload, TestActors.Analyst);
        _ = _engine.RedactForRead(form, payload, TestActors.Analyst);

        Assert.Equal(payloadBefore, TestJson.Compact(payload));
        Assert.Equal(uiBefore, TestJson.Compact(uiSchema));
        Assert.Equal(schemaBefore, TestJson.Compact(form.JsonSchema));
    }

    [Fact]
    public void AddMeridianForms_RegistersAllFormServices()
    {
        var services = new ServiceCollection();
        services.AddMeridianForms();

        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<FormPayloadSanitizer>());
        Assert.NotNull(provider.GetRequiredService<FormValidator>());
        Assert.NotNull(provider.GetRequiredService<FormPayloadRedactor>());
        Assert.NotNull(provider.GetRequiredService<FormEngine>());
    }
}
