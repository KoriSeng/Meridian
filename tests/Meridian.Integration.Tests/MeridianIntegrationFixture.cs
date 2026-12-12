extern alias MeridianHostAllInOne;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MeridianHostAllInOne::Meridian.Host.AllInOne;
using Meridian.Persistence.Postgres;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Xunit;

namespace Meridian.Integration.Tests;

/// <summary>
/// Boots PostgreSQL 18 and RabbitMQ 4 (or uses the
/// MERIDIAN_TEST_POSTGRES / MERIDIAN_TEST_RABBITMQ overrides), migrates as
/// meridian_admin, then hosts Meridian.Host.AllInOne with a runtime
/// connection as the non-superuser meridian_app role.
/// </summary>
public sealed class MeridianIntegrationFixture : IAsyncLifetime
{
    public const string TenantAId = "11111111-1111-1111-1111-111111111111";
    public const string TenantBId = "22222222-2222-2222-2222-222222222222";

    private PostgreSqlContainer? _postgres;
    private RabbitMqContainer? _rabbitMq;
    private MeridianWebApplicationFactory? _factory;

    public string AdminConnectionString { get; private set; } = string.Empty;

    public string AppConnectionString { get; private set; } = string.Empty;

    public string RabbitMqConnectionString { get; private set; } = string.Empty;

    public IServiceProvider Services =>
        _factory?.Services
        ?? throw new InvalidOperationException("The integration host is not started.");

    public async Task InitializeAsync()
    {
        var postgresOverride =
            Environment.GetEnvironmentVariable("MERIDIAN_TEST_POSTGRES");
        var rabbitOverride =
            Environment.GetEnvironmentVariable("MERIDIAN_TEST_RABBITMQ");

        if (string.IsNullOrWhiteSpace(postgresOverride))
        {
            _postgres = new PostgreSqlBuilder("postgres:18-alpine")
                .WithDatabase("meridian")
                .WithUsername("meridian_admin")
                .WithPassword("meridian_dev_password")
                .Build();
            await _postgres.StartAsync().ConfigureAwait(false);
            AdminConnectionString = _postgres.GetConnectionString();
        }
        else
        {
            AdminConnectionString = NormalizeAdminConnectionString(postgresOverride);
        }

        if (string.IsNullOrWhiteSpace(rabbitOverride))
        {
            _rabbitMq = new RabbitMqBuilder("rabbitmq:4-management-alpine")
                .WithUsername("meridian")
                .WithPassword("meridian_dev_password")
                .Build();
            await _rabbitMq.StartAsync().ConfigureAwait(false);
            RabbitMqConnectionString = _rabbitMq.GetConnectionString();
        }
        else
        {
            RabbitMqConnectionString = rabbitOverride;
        }

        AppConnectionString = WithCredentials(
            AdminConnectionString,
            "meridian_app",
            "meridian_app_password");

        await new PostgresMigrationRunner(AdminConnectionString)
            .MigrateAsync()
            .ConfigureAwait(false);

        _factory = new MeridianWebApplicationFactory(this);
        using (var warmup = _factory.CreateClient())
        {
            var response = await warmup.GetAsync("/health").ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }

        // Program also seeds in Development; calling the explicit helper keeps
        // the fixture correct even when host startup ordering changes.
        await VendorOnboardingSeeder.SeedAsync(Services).ConfigureAwait(false);
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync().ConfigureAwait(false);
        }

        if (_rabbitMq is not null)
        {
            await _rabbitMq.DisposeAsync().ConfigureAwait(false);
        }

        if (_postgres is not null)
        {
            await _postgres.DisposeAsync().ConfigureAwait(false);
        }
    }

    public HttpClient CreateClient(string? accessToken = null)
    {
        if (_factory is null)
        {
            throw new InvalidOperationException("The integration host is not started.");
        }

        var client = _factory.CreateClient();
        if (!string.IsNullOrWhiteSpace(accessToken))
        {
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return client;
    }

    public async Task<string> MintTokenAsync(
        string persona,
        CancellationToken cancellationToken = default)
    {
        using var client = CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/dev/token",
            new { persona },
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(
            stream,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return document.RootElement.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException(
                "The development token endpoint returned no access_token.");
    }

    private static string WithCredentials(
        string connectionString,
        string username,
        string password)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Username = username,
            Password = password
        };
        return builder.ConnectionString;
    }

    private static string NormalizeAdminConnectionString(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.Username) ||
            string.Equals(
                builder.Username,
                "meridian_app",
                StringComparison.OrdinalIgnoreCase))
        {
            builder.Username = "meridian_admin";
            builder.Password = "meridian_dev_password";
        }
        else if (string.Equals(
                     builder.Username,
                     "meridian_admin",
                     StringComparison.OrdinalIgnoreCase) &&
                 string.IsNullOrWhiteSpace(builder.Password))
        {
            builder.Password = "meridian_dev_password";
        }

        return builder.ConnectionString;
    }

    private sealed class MeridianWebApplicationFactory
        : WebApplicationFactory<MeridianHostAllInOne::Program>
    {
        private readonly MeridianIntegrationFixture _fixture;

        public MeridianWebApplicationFactory(MeridianIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Meridian"] =
                            _fixture.AppConnectionString,
                        ["ConnectionStrings:MeridianAdmin"] =
                            _fixture.AdminConnectionString,
                        ["ConnectionStrings:RabbitMq"] =
                            _fixture.RabbitMqConnectionString,
                        ["Meridian:Auth:Authority"] = string.Empty,
                        ["Meridian:Auth:Audience"] = "meridian-api",
                        ["Meridian:Auth:RequireHttpsMetadata"] = "false",
                        ["Meridian:Auth:ValidIssuers:0"] =
                            "https://meridian-dev.local",
                        ["Meridian:Auth:DevStub:Issuer"] =
                            "https://meridian-dev.local",
                        ["Meridian:Auth:DevStub:Audience"] =
                            "meridian-api"
                    });
            });
        }
    }
}

[CollectionDefinition("MeridianIntegration")]
public sealed class MeridianIntegrationCollection
    : ICollectionFixture<MeridianIntegrationFixture>;