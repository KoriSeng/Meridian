using Meridian.Messaging.RabbitMq;
using Meridian.Persistence.Postgres;
using Meridian.Worker;

var builder = Host.CreateApplicationBuilder(args);

var connectionString =
    MeridianWorkerConfiguration.GetPostgresConnectionString(builder.Configuration);
var adminConnectionString =
    MeridianWorkerConfiguration.GetAdminConnectionString(builder.Configuration);

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Meridian.Worker requires a PostgreSQL connection string " +
        "(ConnectionStrings:Meridian).");
}

builder.Services.AddMeridianPostgresPersistence(
    connectionString,
    adminConnectionString);
builder.Services.AddMeridianRabbitMq(builder.Configuration);
builder.Services.AddMeridianWorker(builder.Configuration);
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource("Meridian.Worker")
        .AddSource("Meridian.Messaging"));

await builder.Build().RunAsync();