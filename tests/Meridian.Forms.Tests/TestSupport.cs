using System.Text.Json;
using Meridian.Abstractions.Activities;
using Meridian.Forms;

namespace Meridian.Forms.Tests;

internal static class TestJson
{
    public static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static string Compact(JsonElement element) =>
        JsonSerializer.Serialize(element);

    public static string Normalize(string json) =>
        Compact(Parse(json));
}

internal static class TestActors
{
    public static ActorContext Analyst { get; } = new(
        "analyst-1",
        new[] { "procurement.analyst" },
        "Procurement Analyst");

    public static ActorContext RiskOfficer { get; } = new(
        "risk-1",
        new[] { "risk.officer", "procurement.analyst" },
        "Risk Officer");

    public static ActorContext TenantAdmin { get; } = new(
        "admin-1",
        new[] { "tenant.admin" },
        "Tenant Admin");

    public static ActorContext UppercaseAnalyst { get; } = new(
        "analyst-upper",
        new[] { "PROCUREMENT.ANALYST" },
        "Uppercase Analyst");

    public static ActorContext UppercaseRiskOfficer { get; } = new(
        "risk-upper",
        new[] { "RISK.OFFICER" },
        "Uppercase Risk Officer");
}

internal static class FormFixtures
{
    public const string VendorProfileSchema = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "$defs": {
        "address": {
          "type": "object",
          "properties": {
            "line1": { "type": "string" },
            "postalCode": { "type": "string", "pattern": "^[0-9]{5}$" },
            "internalNote": {
              "type": "string",
              "x-write-roles": [ "risk.officer" ],
              "x-read-roles": [ "risk.officer", "tenant.admin" ]
            }
          },
          "required": [ "line1", "postalCode" ]
        },
        "director": {
          "type": "object",
          "properties": {
            "fullName": { "type": "string" },
            "taxId": {
              "type": "string",
              "pattern": "^[0-9-]+$",
              "x-read-roles": [ "risk.officer", "tenant.admin" ]
            },
            "secretFlag": {
              "type": "boolean",
              "x-write-roles": [ "tenant.admin" ],
              "x-read-roles": [ "tenant.admin" ],
              "x-redact-mode": "omit"
            },
            "homeAddress": { "$ref": "#/$defs/address" }
          },
          "required": [ "fullName", "taxId" ]
        }
      },
      "properties": {
        "companyName": { "type": "string", "minLength": 2 },
        "countryCode": { "type": "string", "minLength": 2, "maxLength": 2 },
        "internalRiskOverride": {
          "type": "integer",
          "x-write-roles": [ "risk.officer" ],
          "x-read-roles": [ "risk.officer", "tenant.admin" ]
        },
        "riskNotes": {
          "type": "string",
          "x-write-roles": [ "risk.officer" ],
          "x-read-roles": [ "risk.officer", "tenant.admin" ]
        },
        "address": { "$ref": "#/$defs/address" },
        "directors": {
          "type": "array",
          "items": { "$ref": "#/$defs/director" }
        },
        "history": {
          "type": "array",
          "prefixItems": [
            {
              "type": "object",
              "properties": {
                "event": { "type": "string" },
                "internalCode": {
                  "type": "string",
                  "x-write-roles": [ "risk.officer" ],
                  "x-read-roles": [ "risk.officer", "tenant.admin" ]
                }
              }
            },
            {
              "type": "object",
              "properties": {
                "approvedBy": {
                  "type": "string",
                  "x-read-roles": [ "tenant.admin" ]
                },
                "secret": {
                  "type": "string",
                  "x-write-roles": [ "tenant.admin" ],
                  "x-read-roles": [ "tenant.admin" ],
                  "x-redact-mode": "omit"
                }
              }
            }
          ],
          "items": {
            "type": "object",
            "properties": {
              "note": { "type": "string" },
              "internal": {
                "type": "string",
                "x-write-roles": [ "risk.officer" ],
                "x-read-roles": [ "risk.officer", "tenant.admin" ]
              }
            }
          }
        },
        "metadata": { "type": "object" }
      },
      "required": [ "companyName", "countryCode" ]
    }
    """;

    public const string LegacyDefinitionsSchema = """
    {
      "type": "object",
      "definitions": {
        "address": {
          "type": "object",
          "properties": {
            "city": { "type": "string" },
            "secret": {
              "type": "string",
              "x-write-roles": [ "risk.officer" ],
              "x-read-roles": [ "risk.officer" ]
            }
          }
        }
      },
      "properties": {
        "address": { "$ref": "#/definitions/address" }
      }
    }
    """;

    public const string ReadRolesSchema = """
    {
      "type": "object",
      "properties": {
        "publicField": { "type": "string" },
        "analystOnly": {
          "type": "string",
          "x-read-roles": [ "procurement.analyst" ]
        },
        "riskOnly": {
          "type": "string",
          "x-read-roles": [ "risk.officer" ],
          "x-redact-mode": "omit"
        },
        "adminOnly": {
          "type": "string",
          "x-read-roles": [ "tenant.admin" ]
        },
        "sharedRiskAndAdmin": {
          "type": "string",
          "x-read-roles": [ "risk.officer", "tenant.admin" ]
        }
      },
      "required": [ "publicField" ]
    }
    """;

    public static FormDefinition VendorProfile(JsonElement? uiSchema = null) =>
        new(
            "vendor-profile",
            1,
            TestJson.Parse(VendorProfileSchema),
            uiSchema ?? TestJson.Parse("""{ "layout": "two-column", "opaque": [1, 2, 3] }"""));

    public static FormDefinition LegacyDefinitions() =>
        new(
            "legacy-form",
            1,
            TestJson.Parse(LegacyDefinitionsSchema),
            TestJson.Parse("""{ "designer": "not-a-schema" }"""));

    public static FormDefinition ReadRoles() =>
        new(
            "read-roles",
            1,
            TestJson.Parse(ReadRolesSchema),
            TestJson.Parse("""{ "anything": true }"""));
}