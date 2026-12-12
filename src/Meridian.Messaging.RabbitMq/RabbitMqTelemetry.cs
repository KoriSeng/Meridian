using System.Diagnostics;

namespace Meridian.Messaging.RabbitMq;

internal static class RabbitMqTelemetry
{
    public static readonly ActivitySource ActivitySource =
        new("Meridian.Messaging");
}