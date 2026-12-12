using System.Diagnostics;

namespace Meridian.Api;

internal static class MeridianApiTelemetry
{
    public static readonly ActivitySource ActivitySource = new("Meridian.Api");
}