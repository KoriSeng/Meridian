using System.Text.Json;
using Meridian.Forms;
using Xunit;

namespace Meridian.Forms.Tests;

public sealed class FormPayloadRedactorTests
{
    private const string Sentinel = FormPayloadRedactor.RedactedSentinel;
    private readonly FormPayloadRedactor _redactor = new();

    [Fact]
    public void Redact_SentinelMode_EnforcesReadRolesAcrossRoles()
    {
        var stored = TestJson.Parse("""
        {
          "publicField": "public",
          "analystOnly": "a",
          "riskOnly": "r",
          "adminOnly": "ad",
          "sharedRiskAndAdmin": "s"
        }
        """);
        var form = FormFixtures.ReadRoles();

        var analyst = _redactor.Redact(form, stored, TestActors.Analyst);
        Assert.Equal("public", analyst.GetProperty("publicField").GetString());
        Assert.Equal("a", analyst.GetProperty("analystOnly").GetString());
        Assert.False(analyst.TryGetProperty("riskOnly", out _));
        Assert.Equal(Sentinel, analyst.GetProperty("adminOnly").GetString());
        Assert.Equal(Sentinel, analyst.GetProperty("sharedRiskAndAdmin").GetString());

        var riskOfficer = _redactor.Redact(form, stored, TestActors.RiskOfficer);
        Assert.Equal("a", riskOfficer.GetProperty("analystOnly").GetString());
        Assert.Equal("r", riskOfficer.GetProperty("riskOnly").GetString());
        Assert.Equal(Sentinel, riskOfficer.GetProperty("adminOnly").GetString());
        Assert.Equal("s", riskOfficer.GetProperty("sharedRiskAndAdmin").GetString());

        var tenantAdmin = _redactor.Redact(form, stored, TestActors.TenantAdmin);
        Assert.Equal(Sentinel, tenantAdmin.GetProperty("analystOnly").GetString());
        Assert.False(tenantAdmin.TryGetProperty("riskOnly", out _));
        Assert.Equal("ad", tenantAdmin.GetProperty("adminOnly").GetString());
        Assert.Equal("s", tenantAdmin.GetProperty("sharedRiskAndAdmin").GetString());
    }

    [Fact]
    public void Redact_ReadRoles_AreCaseInsensitive()
    {
        var stored = TestJson.Parse("""
        {
          "publicField": "public",
          "analystOnly": "a",
          "riskOnly": "r",
          "adminOnly": "ad",
          "sharedRiskAndAdmin": "s"
        }
        """);

        var result = _redactor.Redact(
            FormFixtures.ReadRoles(),
            stored,
            TestActors.UppercaseAnalyst);

        Assert.Equal("a", result.GetProperty("analystOnly").GetString());
        Assert.Equal(Sentinel, result.GetProperty("adminOnly").GetString());
    }

    [Fact]
    public void Redact_OmitMode_RemovesEveryUnauthorizedField()
    {
        var stored = TestJson.Parse("""
        {
          "publicField": "public",
          "analystOnly": "a",
          "riskOnly": "r",
          "adminOnly": "ad",
          "sharedRiskAndAdmin": "s"
        }
        """);

        var result = _redactor.Redact(
            FormFixtures.ReadRoles(),
            stored,
            TestActors.Analyst,
            RedactionMode.Omit);

        Assert.Equal(
            TestJson.Normalize("""
            {"publicField":"public","analystOnly":"a"}
            """),
            TestJson.Compact(result));
    }

    [Fact]
    public void Redact_PropertyOmitMode_AppliesWithSentinelDefaultAndOverride()
    {
        var stored = TestJson.Parse("""
        {
          "publicField": "public",
          "analystOnly": "a",
          "riskOnly": "r",
          "adminOnly": "ad",
          "sharedRiskAndAdmin": "s"
        }
        """);
        var form = FormFixtures.ReadRoles();

        var defaultMode = _redactor.Redact(form, stored, TestActors.Analyst);
        Assert.False(defaultMode.TryGetProperty("riskOnly", out _));
        Assert.Equal(Sentinel, defaultMode.GetProperty("adminOnly").GetString());

        var explicitSentinel = _redactor.Redact(
            form,
            stored,
            TestActors.Analyst,
            RedactionMode.Sentinel);
        Assert.False(explicitSentinel.TryGetProperty("riskOnly", out _));
        Assert.Equal(Sentinel, explicitSentinel.GetProperty("adminOnly").GetString());
    }

    [Fact]
    public void Redact_NestedObjectsArraysAndRefs_EnforceReadRoles()
    {
        var stored = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "internalRiskOverride": 9,
          "riskNotes": "risk",
          "address": {
            "line1": "1 Main",
            "postalCode": "12345",
            "internalNote": "note"
          },
          "directors": [
            {
              "fullName": "A",
              "taxId": "123",
              "secretFlag": true,
              "homeAddress": {
                "line1": "2 Main",
                "postalCode": "54321",
                "internalNote": "nested"
              }
            }
          ],
          "history": [
            { "event": "e", "internalCode": "ic" },
            { "approvedBy": "a", "secret": "s" },
            { "note": "n", "internal": "i" }
          ]
        }
        """);
        var form = FormFixtures.VendorProfile();

        var analyst = _redactor.Redact(form, stored, TestActors.Analyst);

        Assert.Equal(Sentinel, analyst.GetProperty("internalRiskOverride").GetString());
        Assert.Equal(Sentinel, analyst.GetProperty("riskNotes").GetString());
        Assert.Equal(
            Sentinel,
            analyst.GetProperty("address").GetProperty("internalNote").GetString());

        var analystDirector = analyst.GetProperty("directors")[0];
        Assert.Equal(Sentinel, analystDirector.GetProperty("taxId").GetString());
        Assert.False(analystDirector.TryGetProperty("secretFlag", out _));
        Assert.Equal(
            Sentinel,
            analystDirector.GetProperty("homeAddress").GetProperty("internalNote").GetString());

        var analystHistory = analyst.GetProperty("history");
        Assert.Equal(Sentinel, analystHistory[0].GetProperty("internalCode").GetString());
        Assert.Equal(Sentinel, analystHistory[1].GetProperty("approvedBy").GetString());
        Assert.False(analystHistory[1].TryGetProperty("secret", out _));
        Assert.Equal(Sentinel, analystHistory[2].GetProperty("internal").GetString());

        var riskOfficer = _redactor.Redact(form, stored, TestActors.RiskOfficer);
        Assert.Equal(9, riskOfficer.GetProperty("internalRiskOverride").GetInt32());
        Assert.Equal("risk", riskOfficer.GetProperty("riskNotes").GetString());
        Assert.Equal(
            "note",
            riskOfficer.GetProperty("address").GetProperty("internalNote").GetString());
        var riskDirector = riskOfficer.GetProperty("directors")[0];
        Assert.Equal("123", riskDirector.GetProperty("taxId").GetString());
        Assert.False(riskDirector.TryGetProperty("secretFlag", out _));
        Assert.Equal(
            "nested",
            riskDirector.GetProperty("homeAddress").GetProperty("internalNote").GetString());
        var riskHistory = riskOfficer.GetProperty("history");
        Assert.Equal("ic", riskHistory[0].GetProperty("internalCode").GetString());
        Assert.Equal(Sentinel, riskHistory[1].GetProperty("approvedBy").GetString());
        Assert.False(riskHistory[1].TryGetProperty("secret", out _));
        Assert.Equal("i", riskHistory[2].GetProperty("internal").GetString());

        var tenantAdmin = _redactor.Redact(form, stored, TestActors.TenantAdmin);
        var adminDirector = tenantAdmin.GetProperty("directors")[0];
        Assert.True(adminDirector.GetProperty("secretFlag").GetBoolean());
        Assert.Equal(
            "s",
            tenantAdmin.GetProperty("history")[1].GetProperty("secret").GetString());
        Assert.Equal(
            "a",
            tenantAdmin.GetProperty("history")[1].GetProperty("approvedBy").GetString());
    }

    [Fact]
    public void Redact_ResolvesLegacyDefinitionsReferences()
    {
        var stored = TestJson.Parse("""
        {
          "address": {
            "city": "Austin",
            "secret": "classified"
          }
        }
        """);
        var form = FormFixtures.LegacyDefinitions();

        var sentinel = _redactor.Redact(form, stored, TestActors.Analyst);
        Assert.Equal("Austin", sentinel.GetProperty("address").GetProperty("city").GetString());
        Assert.Equal(
            Sentinel,
            sentinel.GetProperty("address").GetProperty("secret").GetString());

        var omitted = _redactor.Redact(
            form,
            stored,
            TestActors.Analyst,
            RedactionMode.Omit);
        Assert.False(omitted.GetProperty("address").TryGetProperty("secret", out _));
    }

    [Fact]
    public void Redact_PreservesUndeclaredProperties()
    {
        var stored = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "metadata": {
            "anything": { "deep": 1 },
            "x": true
          }
        }
        """);

        var result = _redactor.Redact(
            FormFixtures.VendorProfile(),
            stored,
            TestActors.Analyst,
            RedactionMode.Omit);

        Assert.Equal(
            TestJson.Normalize("""
            {"anything":{"deep":1},"x":true}
            """),
            TestJson.Compact(result.GetProperty("metadata")));
    }

    [Fact]
    public void Redact_DoesNotMutateStoredPayload()
    {
        var stored = TestJson.Parse("""
        {
          "publicField": "public",
          "analystOnly": "a",
          "riskOnly": "r",
          "adminOnly": "ad",
          "sharedRiskAndAdmin": "s"
        }
        """);
        var before = TestJson.Compact(stored);
        var form = FormFixtures.ReadRoles();

        _ = _redactor.Redact(form, stored, TestActors.Analyst);
        _ = _redactor.Redact(form, stored, TestActors.Analyst, RedactionMode.Omit);

        Assert.Equal(before, TestJson.Compact(stored));
    }
}