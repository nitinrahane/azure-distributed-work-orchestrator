using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Orchestrator.Application;

namespace Orchestrator.Infrastructure;

public static class Observability
{
    public static IServiceCollection AddOrchestratorTelemetry(this IServiceCollection services, IConfiguration configuration, string roleName)
    {
        var useAzureMonitor = !string.IsNullOrWhiteSpace(configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]);
        var telemetry = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(roleName))
            .WithTracing(tracing =>
            {
                tracing.AddSource(Telemetry.ServiceName).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation();
                if (!useAzureMonitor) tracing.AddOtlpExporter();
            })
            .WithMetrics(metrics =>
            {
                metrics.AddMeter(Telemetry.ServiceName).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeInstrumentation();
                if (!useAzureMonitor) metrics.AddOtlpExporter();
            });

        if (useAzureMonitor) telemetry.UseAzureMonitor();
        return services;
    }
}
