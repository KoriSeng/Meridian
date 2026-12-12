using Meridian.Api;
using Meridian.Persistence.Postgres;
using Meridian.Persistence.Postgres.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Meridian.Host.AllInOne;

/// <summary>
/// Seeds the Tenant A vendor-onboarding sample: two dual-schema forms and the
/// published workflow used by local development and integration tests.
/// </summary>
public static class VendorOnboardingSeeder
{
    public static readonly Guid TenantAId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    private const string VendorProfileSchema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "properties": {
            "companyName": { "type": "string", "minLength": 1 },
            "countryCode": { "type": "string", "minLength": 2, "maxLength": 2 },
            "taxId": {
              "type": "string",
              "x-read-roles": [ "risk.officer", "tenant.admin" ]
            },
            "internalRiskNotes": {
              "type": "string",
              "x-write-roles": [ "risk.officer" ],
              "x-read-roles": [ "risk.officer" ]
            }
          },
          "required": [ "companyName", "countryCode", "taxId" ],
          "additionalProperties": false
        }
        """;

    private const string VendorProfileUiSchema = """
        {
          "type": "VerticalLayout",
          "elements": [
            { "type": "Control", "scope": "#/properties/companyName" },
            { "type": "Control", "scope": "#/properties/countryCode" },
            { "type": "Control", "scope": "#/properties/taxId" },
            { "type": "Control", "scope": "#/properties/internalRiskNotes" }
          ]
        }
        """;

    private const string RiskSignoffSchema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "properties": {
            "decision": { "type": "string", "enum": [ "approve", "reject" ] },
            "comments": { "type": "string" }
          },
          "required": [ "decision" ],
          "additionalProperties": false
        }
        """;

    private const string RiskSignoffUiSchema = """
        {
          "type": "VerticalLayout",
          "elements": [
            { "type": "Control", "scope": "#/properties/decision" },
            { "type": "Control", "scope": "#/properties/comments" }
          ]
        }
        """;

    private const string VendorOnboardingExecution = """
        {
          "entryNodeId": "intake_form",
          "nodes": {
            "intake_form": {
              "type": "human.form",
              "formKey": "vendor-profile",
              "formVersion": 1,
              "assigneeRoles": [ "procurement.analyst" ]
            },
            "sanctions_check": {
              "type": "activity",
              "activityKey": "compliance.sanctions-screen",
              "inputMap": {
                "legalName": "steps.intake_form.output.companyName",
                "countryCode": "steps.intake_form.output.countryCode"
              },
              "retry": { "maxAttempts": 3, "backoffSeconds": 15 }
            },
            "exec_approval": {
              "type": "human.form",
              "formKey": "risk-signoff",
              "formVersion": 1,
              "assigneeRoles": [ "risk.officer" ]
            }
          },
          "edges": [
            { "from": "intake_form", "to": "sanctions_check" },
            {
              "from": "sanctions_check",
              "to": "exec_approval",
              "when": "steps.sanctions_check.output.riskScore >= 70"
            }
          ]
        }
        """;

    private const string VendorOnboardingCanvas = """
        {
          "viewport": { "x": 0, "y": 0, "zoom": 1 },
          "nodes": {
            "intake_form": { "position": { "x": 120, "y": 80 } },
            "sanctions_check": { "position": { "x": 380, "y": 80 } },
            "exec_approval": { "position": { "x": 640, "y": 80 } }
          }
        }
        """;

    public static Task SeedAsync(
        IServiceProvider services,
        CancellationToken cancellationToken = default) =>
        SeedAsync(services, TenantAId, cancellationToken);

    public static async Task SeedAsync(
        IServiceProvider services,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var configuration = services.GetService<IConfiguration>();
        if (configuration is not null)
        {
            var adminConnectionString =
                MeridianApiConfiguration.GetAdminConnectionString(configuration);
            if (!string.IsNullOrWhiteSpace(adminConnectionString))
            {
                await new PostgresMigrationRunner(adminConnectionString)
                    .MigrateAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var sessions = services.GetRequiredService<ITenantDbSessionFactory>();
        var forms = services.GetRequiredService<FormDefinitionRepository>();
        var workflows =
            services.GetRequiredService<WorkflowDefinitionRepository>();

        await using var session = await sessions
            .CreateAsync(tenantId, cancellationToken)
            .ConfigureAwait(false);

        await forms.UpsertAsync(
            session,
            "vendor-profile",
            1,
            VendorProfileSchema,
            VendorProfileUiSchema,
            "system:seeder",
            cancellationToken).ConfigureAwait(false);

        await forms.UpsertAsync(
            session,
            "risk-signoff",
            1,
            RiskSignoffSchema,
            RiskSignoffUiSchema,
            "system:seeder",
            cancellationToken).ConfigureAwait(false);

        var existing = await workflows.GetByKeyAndVersionAsync(
            session,
            "vendor-onboarding",
            1,
            cancellationToken).ConfigureAwait(false);

        if (existing is null)
        {
            await workflows.CreateDraftAsync(
                session,
                "vendor-onboarding",
                1,
                VendorOnboardingExecution,
                "system:seeder",
                VendorOnboardingCanvas,
                cancellationToken).ConfigureAwait(false);
            await workflows.PublishAsync(
                session,
                "vendor-onboarding",
                1,
                cancellationToken).ConfigureAwait(false);
        }
        else if (!string.Equals(
                     existing.Status,
                     "Published",
                     StringComparison.Ordinal))
        {
            await workflows.PublishAsync(
                session,
                "vendor-onboarding",
                1,
                cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}