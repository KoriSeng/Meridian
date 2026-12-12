using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Meridian.Integration.Tests;

internal static class IntegrationTestHelpers
{
    public static async Task<Guid> CreateVendorRunAsync(
        HttpClient client,
        CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/v1/runs",
            new
            {
                definitionKey = "vendor-onboarding",
                version = 1,
                input = new { }
            },
            cancellationToken).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false));
        Assert.Equal(
            "Suspended",
            document.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            "intake_form",
            document.RootElement.GetProperty("currentNodeId").GetString());
        return document.RootElement.GetProperty("runId").GetGuid();
    }

    public static async Task<Guid> SubmitIntakeAsync(
        HttpClient client,
        Guid runId,
        object payload,
        CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/runs/{runId}/tasks/intake_form/submit",
            payload,
            cancellationToken).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false));
        return document.RootElement.GetProperty("submissionId").GetGuid();
    }
}