using System.Text.Json;
using Meridian.Abstractions.Activities;
using Meridian.Engine;
using Meridian.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meridian.Engine.Tests;

public sealed class ActivitySdkTests
{
    [Fact]
    public void ActivityResult_factories_set_discriminated_state()
    {
        var success = ActivityResult<string>.Succeeded("ok");
        Assert.Equal(ActivityResultStatus.Succeeded, success.Status);
        Assert.Equal("ok", success.Output);
        Assert.Null(success.RetryDelay);

        var suspend = ActivityResult<string>.Suspend("waiting");
        Assert.Equal(ActivityResultStatus.Suspend, suspend.Status);
        Assert.Equal("waiting", suspend.Message);

        var retry = ActivityResult<string>.RetryAfter(
            TimeSpan.FromSeconds(30),
            "rate limited");
        Assert.Equal(ActivityResultStatus.RetryAfter, retry.Status);
        Assert.Equal(TimeSpan.FromSeconds(30), retry.RetryDelay);
        Assert.Equal("rate limited", retry.Message);

        var fail = ActivityResult<string>.Fail("bad");
        Assert.Equal(ActivityResultStatus.Fail, fail.Status);
        Assert.Equal("bad", fail.Message);
    }

    [Fact]
    public async Task ExecuteRawAsync_deserializes_camel_case_and_serializes_output()
    {
        var activity = new SanctionsCheckActivity();
        var context = new ActivityContext(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            new ActorContext("alice", new[] { "risk.officer" }),
            Guid.NewGuid(),
            "sanctions_check",
            "run:node:1");

        var result = await activity.ExecuteRawAsync(
            JsonDocument.Parse("""{ "legalName": "High Risk Ltd", "countryCode": "US" }""")
                .RootElement,
            context,
            CancellationToken.None);

        Assert.Equal(ActivityResultStatus.Succeeded, result.Status);
        Assert.Equal(85, result.Output!.Value.GetProperty("riskScore").GetInt32());
        Assert.Contains(
            "ref-run:node:1",
            result.Output.Value.GetProperty("providerRef").GetString());
    }

    [Fact]
    public void AddMeridianActivity_generates_camel_case_json_schemas()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<SchemaActivity>();

        var descriptor = harness.ActivityRegistry.GetDescriptor("test.schema");

        Assert.Equal("Schema Activity", descriptor.DisplayName);
        Assert.Equal("General", descriptor.Category);
        Assert.Equal(typeof(SchemaInput), descriptor.InputType);
        Assert.Equal(typeof(SchemaOutput), descriptor.OutputType);

        var inputProperties = descriptor.InputSchema["properties"]!.AsObject();
        Assert.True(inputProperties.ContainsKey("companyName"));
        Assert.False(inputProperties.ContainsKey("CompanyName"));
        Assert.True(inputProperties.ContainsKey("employeeCount"));
        Assert.True(inputProperties.ContainsKey("address"));

        var outputProperties = descriptor.OutputSchema["properties"]!.AsObject();
        Assert.True(outputProperties.ContainsKey("approved"));
        Assert.True(outputProperties.ContainsKey("reason"));
        Assert.False(outputProperties.ContainsKey("Approved"));
    }

    [Fact]
    public void ActivityRegistry_resolves_registered_activities_and_rejects_unknown_keys()
    {
        using var harness = new WorkflowTestHarness();
        harness.AddActivity<SchemaActivity>();

        var activity = harness.ActivityRegistry.Resolve("test.schema");
        Assert.Equal(typeof(SchemaInput), activity.InputType);
        Assert.Equal(typeof(SchemaOutput), activity.OutputType);

        Assert.True(harness.ActivityRegistry.TryResolve("test.schema", out var found));
        Assert.NotNull(found);
        Assert.False(harness.ActivityRegistry.TryResolve("missing", out var missing));
        Assert.Null(missing);
        Assert.Throws<KeyNotFoundException>(
            () => harness.ActivityRegistry.Resolve("missing"));
        Assert.Throws<KeyNotFoundException>(
            () => harness.ActivityRegistry.GetDescriptor("missing"));
    }

    [Fact]
    public void AddMeridianActivity_requires_metadata()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(
            () => services.AddMeridianActivity<MissingMetadataActivity>());

        Assert.Contains("ActivityMetadata", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddMeridianActivity_rejects_duplicate_keys()
    {
        var services = new ServiceCollection();
        services.AddMeridianActivity<DuplicateActivityA>();

        var exception = Assert.Throws<InvalidOperationException>(
            () => services.AddMeridianActivity<DuplicateActivityB>());

        Assert.Contains("test.duplicate", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddMeridianActivity_instance_registration_resolves_same_instance()
    {
        var instance = new SchemaActivity();
        var services = new ServiceCollection();
        services.AddMeridianActivity(instance);
        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<IActivityRegistry>();
        Assert.Same(instance, registry.Resolve("test.schema"));
    }
}