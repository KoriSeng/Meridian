using Microsoft.Extensions.Configuration;

namespace Meridian.Api;

/// <summary>Resolves Meridian connection strings from environment or configuration.</summary>
public static class MeridianApiConfiguration
{
    public static string? GetPostgresConnectionString(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return FirstNonEmpty(
            configuration.GetConnectionString("Meridian"),
            configuration["Meridian:Postgres:ConnectionString"],
            configuration["Postgres:ConnectionString"]);
    }

    public static string? GetAdminConnectionString(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return FirstNonEmpty(
            configuration.GetConnectionString("MeridianAdmin"),
            configuration["Meridian:Postgres:AdminConnectionString"],
            configuration["Postgres:AdminConnectionString"]);
    }

    public static string? GetRabbitMqConnectionString(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return FirstNonEmpty(
            configuration.GetConnectionString("RabbitMq"),
            configuration["Meridian:RabbitMq:ConnectionString"],
            configuration["RabbitMq:ConnectionString"]);
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}