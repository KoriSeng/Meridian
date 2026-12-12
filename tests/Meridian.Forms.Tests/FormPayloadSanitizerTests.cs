using System.Text.Json;
using Meridian.Forms;
using Xunit;

namespace Meridian.Forms.Tests;

public sealed class FormPayloadSanitizerTests
{
    private readonly FormPayloadSanitizer _sanitizer = new();

    [Fact]
    public void Sanitize_StripsUndeclaredRootProperties_AndEscapesJsonPointers()
    {
        var schema = TestJson.Parse("""
        {
          "type": "object",
          "properties": {
            "name": { "type": "string" }
          }
        }
        """);
        var payload = TestJson.Parse("""
        {
          "name": "Acme",
          "internalRiskOverride": 99,
          "weird~name/with": { "x": 1 }
        }
        """);
        var original = TestJson.Compact(payload);

        var result = _sanitizer.Sanitize(payload, schema, TestActors.Analyst);

        Assert.Equal("""
        {"name":"Acme"}
        """, TestJson.Compact(result.Data));
        Assert.Equal(
            new[] { "/internalRiskOverride", "/weird~0name~1with" },
            result.StrippedPaths);
        Assert.Equal(original, TestJson.Compact(payload));
    }

    [Fact]
    public void Sanitize_StripsNestedUndeclaredAndWriteProtectedProperties()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "address": {
            "line1": "1 Main",
            "postalCode": "12345",
            "internalNote": "risk only",
            "extra": "strip"
          },
          "internalRiskOverride": 5,
          "injectedRoot": true
        }
        """);

        var result = _sanitizer.Sanitize(
            payload,
            FormFixtures.VendorProfile().JsonSchema,
            TestActors.Analyst);

        Assert.Equal(
            new[]
            {
                "/address/internalNote",
                "/address/extra",
                "/internalRiskOverride",
                "/injectedRoot"
            },
            result.StrippedPaths);

        using var document = JsonDocument.Parse(TestJson.Compact(result.Data));
        var root = document.RootElement;
        var address = root.GetProperty("address");

        Assert.False(address.TryGetProperty("internalNote", out _));
        Assert.False(address.TryGetProperty("extra", out _));
        Assert.False(root.TryGetProperty("internalRiskOverride", out _));
        Assert.False(root.TryGetProperty("injectedRoot", out _));
        Assert.Equal("12345", address.GetProperty("postalCode").GetString());
    }

    [Fact]
    public void Sanitize_ArrayItemsAndNestedRefs_UseExactIndexPointers()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "directors": [
            {
              "fullName": "A",
              "taxId": "123-45-6789",
              "secretFlag": true,
              "injected": "x"
            },
            {
              "fullName": "B",
              "taxId": "987-65-4321",
              "secretFlag": false,
              "homeAddress": {
                "line1": "2 Main",
                "postalCode": "54321",
                "internalNote": "nested",
                "extra": 1
              }
            }
          ]
        }
        """);

        var result = _sanitizer.Sanitize(
            payload,
            FormFixtures.VendorProfile().JsonSchema,
            TestActors.Analyst);

        Assert.Equal(
            new[]
            {
                "/directors/0/secretFlag",
                "/directors/0/injected",
                "/directors/1/secretFlag",
                "/directors/1/homeAddress/internalNote",
                "/directors/1/homeAddress/extra"
            },
            result.StrippedPaths);

        using var document = JsonDocument.Parse(TestJson.Compact(result.Data));
        var directors = document.RootElement.GetProperty("directors");
        Assert.Equal("123-45-6789", directors[0].GetProperty("taxId").GetString());
        Assert.False(directors[0].TryGetProperty("secretFlag", out _));
        Assert.False(directors[1].TryGetProperty("secretFlag", out _));
        Assert.Equal(
            "2 Main",
            directors[1].GetProperty("homeAddress").GetProperty("line1").GetString());
    }

    [Fact]
    public void Sanitize_WriteRoles_AreCaseInsensitive()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "internalRiskOverride": 7,
          "riskNotes": "elevated",
          "address": {
            "line1": "1 Main",
            "postalCode": "12345",
            "internalNote": "risk note"
          }
        }
        """);

        var result = _sanitizer.Sanitize(
            payload,
            FormFixtures.VendorProfile().JsonSchema,
            TestActors.UppercaseRiskOfficer);

        Assert.Empty(result.StrippedPaths);
        Assert.Equal(7, result.Data.GetProperty("internalRiskOverride").GetInt32());
        Assert.Equal(
            "risk note",
            result.Data.GetProperty("address").GetProperty("internalNote").GetString());
    }

    [Fact]
    public void Sanitize_TenantAdmin_CanWriteAdminOnlyFields()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "directors": [
            { "fullName": "A", "taxId": "123", "secretFlag": true }
          ]
        }
        """);

        var result = _sanitizer.Sanitize(
            payload,
            FormFixtures.VendorProfile().JsonSchema,
            TestActors.TenantAdmin);

        Assert.Empty(result.StrippedPaths);
        Assert.True(
            result.Data.GetProperty("directors")[0].GetProperty("secretFlag").GetBoolean());
    }

    [Fact]
    public void Sanitize_TraversesPrefixItemsAndItems()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "history": [
            { "event": "submitted", "internalCode": "x", "extra0": 1 },
            { "approvedBy": "risk", "secret": "s", "extra1": 2 },
            { "note": "n", "internal": "i", "extra2": 3 }
          ]
        }
        """);

        var result = _sanitizer.Sanitize(
            payload,
            FormFixtures.VendorProfile().JsonSchema,
            TestActors.Analyst);

        Assert.Equal(
            new[]
            {
                "/history/0/internalCode",
                "/history/0/extra0",
                "/history/1/secret",
                "/history/1/extra1",
                "/history/2/internal",
                "/history/2/extra2"
            },
            result.StrippedPaths);

        using var document = JsonDocument.Parse(TestJson.Compact(result.Data));
        var history = document.RootElement.GetProperty("history");
        Assert.Equal("submitted", history[0].GetProperty("event").GetString());
        Assert.False(history[0].TryGetProperty("internalCode", out _));
        Assert.Equal("risk", history[1].GetProperty("approvedBy").GetString());
        Assert.False(history[1].TryGetProperty("secret", out _));
        Assert.Equal("n", history[2].GetProperty("note").GetString());
        Assert.False(history[2].TryGetProperty("internal", out _));
    }

    [Fact]
    public void Sanitize_ResolvesLegacyDefinitionsReferences()
    {
        var payload = TestJson.Parse("""
        {
          "address": {
            "city": "Austin",
            "secret": "classified",
            "extra": true
          }
        }
        """);

        var result = _sanitizer.Sanitize(
            payload,
            FormFixtures.LegacyDefinitions().JsonSchema,
            TestActors.Analyst);

        Assert.Equal(
            new[] { "/address/secret", "/address/extra" },
            result.StrippedPaths);
        Assert.Equal(
            "Austin",
            result.Data.GetProperty("address").GetProperty("city").GetString());
    }

    [Fact]
    public void Sanitize_ObjectWithoutDeclaredProperties_IsPreservedVerbatim()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "metadata": {
            "anything": { "deep": 1 },
            "x": true
          }
        }
        """);

        var result = _sanitizer.Sanitize(
            payload,
            FormFixtures.VendorProfile().JsonSchema,
            TestActors.Analyst);

        Assert.Empty(result.StrippedPaths);
        Assert.Equal(
            TestJson.Normalize("""
            {"anything":{"deep":1},"x":true}
            """),
            TestJson.Compact(result.Data.GetProperty("metadata")));
    }
}