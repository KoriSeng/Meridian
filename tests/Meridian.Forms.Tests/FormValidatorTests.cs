using System.Text.Json;
using Meridian.Forms;
using Xunit;

namespace Meridian.Forms.Tests;

public sealed class FormValidatorTests
{
    private readonly FormValidator _validator = new();

    [Fact]
    public void Validate_ValidPayload_ReturnsSuccess()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "internalRiskOverride": 4,
          "address": { "line1": "1 Main", "postalCode": "12345" },
          "directors": [
            { "fullName": "A", "taxId": "123-45-6789" }
          ]
        }
        """);

        var result = _validator.Validate(FormFixtures.VendorProfile(), payload);

        Assert.True(result.IsValid);
        Assert.Null(result.Problem);
    }

    [Fact]
    public void Validate_TopLevelFailures_ProduceRfc9457ProblemWithPointers()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "A",
          "countryCode": "USA"
        }
        """);

        var result = _validator.Validate(FormFixtures.VendorProfile(), payload);

        Assert.False(result.IsValid);
        var problem = Assert.IsType<FormValidationProblem>(result.Problem);

        Assert.Equal("https://meridian.dev/problems/form-validation-failed", problem.Type);
        Assert.Equal("Form validation failed", problem.Title);
        Assert.Equal(422, problem.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Detail));

        Assert.Equal(
            new[] { "/companyName", "/countryCode" },
            problem.Errors.Keys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.All(problem.Errors.Values, messages => Assert.NotEmpty(messages));
    }

    [Fact]
    public void Validate_NestedObjectFailure_UsesFullPointer()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "address": {
            "line1": "1 Main",
            "postalCode": "abc"
          }
        }
        """);

        var result = _validator.Validate(FormFixtures.VendorProfile(), payload);

        Assert.False(result.IsValid);
        Assert.Contains("/address/postalCode", result.Problem!.Errors.Keys);
        Assert.DoesNotContain("/address", result.Problem.Errors.Keys);
    }

    [Fact]
    public void Validate_ArrayItemFailures_UseIndexPointers()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "directors": [
            { "fullName": "A", "taxId": 123 },
            { "fullName": "B", "taxId": "not-valid!" }
          ]
        }
        """);

        var result = _validator.Validate(FormFixtures.VendorProfile(), payload);

        Assert.False(result.IsValid);
        Assert.Contains("/directors/0/taxId", result.Problem!.Errors.Keys);
        Assert.Contains("/directors/1/taxId", result.Problem.Errors.Keys);
    }

    [Fact]
    public void Validate_MissingRequiredAtRoot_UsesRootPointer()
    {
        var payload = TestJson.Parse("{}");

        var result = _validator.Validate(FormFixtures.VendorProfile(), payload);

        Assert.False(result.IsValid);
        Assert.True(result.Problem!.Errors.ContainsKey("/"));
        Assert.Contains(
            result.Problem.Errors["/"],
            message => message.Contains("companyName", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_MissingNestedRequired_UsesContainingObjectPointer()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "address": { "line1": "1 Main" }
        }
        """);

        var result = _validator.Validate(FormFixtures.VendorProfile(), payload);

        Assert.False(result.IsValid);
        Assert.True(result.Problem!.Errors.ContainsKey("/address"));
        Assert.Contains(
            result.Problem.Errors["/address"],
            message => message.Contains("postalCode", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_UsesDraft202012PrefixItemsAndItemsSemantics()
    {
        var schema = TestJson.Parse("""
        {
          "type": "array",
          "prefixItems": [
            { "type": "string" }
          ],
          "items": { "type": "integer" }
        }
        """);
        var payload = TestJson.Parse("""
        ["first", 1, "not-an-integer"]
        """);

        var result = _validator.Validate(payload, schema);

        Assert.False(result.IsValid);
        Assert.Contains("/2", result.Problem!.Errors.Keys);
    }

    [Fact]
    public void Validate_EscapesJsonPointerPropertyNames()
    {
        var schema = TestJson.Parse("""
        {
          "type": "object",
          "properties": {
            "a/b": { "type": "string" },
            "m~n": { "type": "integer" }
          }
        }
        """);
        var payload = TestJson.Parse("""
        {
          "a/b": 1,
          "m~n": "not-an-integer"
        }
        """);

        var result = _validator.Validate(payload, schema);

        Assert.False(result.IsValid);
        Assert.Contains("/a~1b", result.Problem!.Errors.Keys);
        Assert.Contains("/m~0n", result.Problem!.Errors.Keys);
    }

    [Fact]
    public void Validate_PrefixItemsTailObjectFailures_UseAbsolutePointers()
    {
        var schema = TestJson.Parse("""
        {
          "type": "array",
          "prefixItems": [
            {
              "type": "object",
              "properties": { "name": { "type": "string" } },
              "required": [ "name" ]
            }
          ],
          "items": {
            "type": "object",
            "properties": { "value": { "type": "integer" } },
            "required": [ "value" ]
          }
        }
        """);
        var payload = TestJson.Parse("""
        [
          { "name": "ok" },
          { "value": "bad" },
          {}
        ]
        """);

        var result = _validator.Validate(payload, schema);

        Assert.False(result.IsValid);
        Assert.Contains("/1/value", result.Problem!.Errors.Keys);
        Assert.Contains("/2", result.Problem.Errors.Keys);
        Assert.Contains(
            result.Problem.Errors["/2"],
            message => message.Contains("value", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_NestedPrefixItemsTails_UseAbsolutePointers()
    {
        var schema = TestJson.Parse("""
        {
          "type": "array",
          "prefixItems": [ { "type": "string" } ],
          "items": {
            "type": "array",
            "prefixItems": [ { "type": "integer" } ],
            "items": { "type": "boolean" }
          }
        }
        """);
        var payload = TestJson.Parse("""
        [
          "x",
          [1, true, "bad"],
          [2, false, 3]
        ]
        """);

        var result = _validator.Validate(payload, schema);

        Assert.False(result.IsValid);
        Assert.Contains("/1/2", result.Problem!.Errors.Keys);
        Assert.Contains("/2/2", result.Problem.Errors.Keys);
    }

    [Fact]
    public void Validate_TailItemsBehindRef_UseAbsolutePointers()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "Acme",
          "countryCode": "US",
          "history": [
            { "event": "e" },
            { "approvedBy": "a", "secret": 2 },
            { "note": 123, "internal": 456 }
          ]
        }
        """);

        var result = _validator.Validate(FormFixtures.VendorProfile(), payload);

        Assert.False(result.IsValid);
        Assert.Contains("/history/1/secret", result.Problem!.Errors.Keys);
        Assert.Contains("/history/2/note", result.Problem.Errors.Keys);
        Assert.Contains("/history/2/internal", result.Problem.Errors.Keys);
    }

    [Fact]
    public void Validate_TailRefItems_UseAbsolutePointers()
    {
        var schema = TestJson.Parse("""
        {
          "type": "array",
          "$defs": {
            "item": {
              "type": "object",
              "properties": { "value": { "type": "integer" } },
              "required": [ "value" ]
            }
          },
          "prefixItems": [ { "type": "string" } ],
          "items": { "$ref": "#/$defs/item" }
        }
        """);
        var payload = TestJson.Parse("""
        [
          "x",
          { "value": "bad" },
          {}
        ]
        """);

        var result = _validator.Validate(payload, schema);

        Assert.False(result.IsValid);
        Assert.Contains("/1/value", result.Problem!.Errors.Keys);
        Assert.Contains("/2", result.Problem.Errors.Keys);
    }

    [Fact]
    public void Validate_DoesNotMutatePayloadOrSchema()
    {
        var payload = TestJson.Parse("""
        {
          "companyName": "A",
          "countryCode": "US"
        }
        """);
        var schema = FormFixtures.VendorProfile().JsonSchema;
        var payloadBefore = TestJson.Compact(payload);
        var schemaBefore = TestJson.Compact(schema);

        _ = _validator.Validate(payload, schema);

        Assert.Equal(payloadBefore, TestJson.Compact(payload));
        Assert.Equal(schemaBefore, TestJson.Compact(schema));
    }
}