using Meridian.Persistence.Postgres.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace Meridian.Persistence.Postgres;

public static class MeridianPostgresServiceCollectionExtensions
{
    public static IServiceCollection AddMeridianPostgresPersistence(
        this IServiceCollection services,
        string connectionString,
        string? adminConnectionString = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var migrationConnectionString = string.IsNullOrWhiteSpace(adminConnectionString)
            ? connectionString
            : adminConnectionString;

        var sessionFactory = new TenantDbSessionFactory(connectionString);
        services.AddSingleton(sessionFactory);
        services.AddSingleton<ITenantDbSessionFactory>(sessionFactory);
        services.AddSingleton(new PostgresMigrationRunner(migrationConnectionString));

        services.AddSingleton<WorkflowDefinitionRepository>();
        services.AddSingleton<WorkflowRunRepository>();
        services.AddSingleton<WorkflowStepRepository>();
        services.AddSingleton<FormDefinitionRepository>();
        services.AddSingleton<FormSubmissionRepository>();
        services.AddSingleton(new OutboxRepository(connectionString));
        services.AddSingleton<InboxRepository>();
        services.AddSingleton<AuditEventRepository>();

        return services;
    }
}
