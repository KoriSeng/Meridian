using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Meridian.Integration.Tests;

[Collection("MeridianIntegration")]
public sealed class RbacFieldRedactionTests
{
    private readonly MeridianIntegrationFixture _fixture;

    public RbacFieldRedactionTests(MeridianIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task SubmissionRead_RedactsTaxId_ForSubmitter_ButNotApprover()
    {
        var submitterToken = await _fixture.MintTokenAsync("tenant-a:submitter");
        using var submitterClient = _fixture.CreateClient(submitterToken);

        var runId = await IntegrationTestHelpers.CreateVendorRunAsync(
            submitterClient);
        var submissionId = await IntegrationTestHelpers.SubmitIntakeAsync(
            submitterClient,
            runId,
            new
            {
                companyName = "High Risk Ltd",
                countryCode = "RU",
                taxId = "99-1234567"
            });

        var submitterView = await submitterClient.GetFromJsonAsync<JsonElement>(
            $"/api/v1/submissions/{submissionId}");
        Assert.Equal(
            "[REDACTED]",
            submitterView.GetProperty("data").GetProperty("taxId").GetString());

        var approverToken = await _fixture.MintTokenAsync("tenant-a:approver");
        using var approverClient = _fixture.CreateClient(approverToken);
        using var approverResponse = await approverClient.GetAsync(
            $"/api/v1/submissions/{submissionId}");
        Assert.Equal(HttpStatusCode.OK, approverResponse.StatusCode);
        using var approverDocument = JsonDocument.Parse(
            await approverResponse.Content.ReadAsStringAsync());
        Assert.Equal(
            "99-1234567",
            approverDocument.RootElement
                .GetProperty("data")
                .GetProperty("taxId")
                .GetString());
    }
}
