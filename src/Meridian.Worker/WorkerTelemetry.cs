using System.Diagnostics;

namespace Meridian.Worker;

internal static class WorkerTelemetry
{
    public static readonly ActivitySource ActivitySource =
        new("Meridian.Worker");
}