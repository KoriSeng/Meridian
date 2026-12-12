using Microsoft.Extensions.Configuration;

namespace Meridian.Worker;

internal static class MeridianWorkerConfiguration
{
    public static string? GetPostgresConnectionString(IConfiguration configuration) =>
        FirstNonEmpty(
            configuration.GetConnectionString("Meridian"),
            configuration["Meridian:Postgres:ConnectionString"],
            configuration["Postgres:ConnectionString"]);

    public static string? GetAdminConnectionString(IConfiguration configuration) =>
        FirstNonEmpty(
            configuration.GetConnectionString("MeridianAdmin"),
            configuration["Meridian:Postgres:AdminConnectionString"],
            configuration["Postgres:AdminConnectionString"]);

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}