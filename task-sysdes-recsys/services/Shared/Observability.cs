using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using PulseFeed.Shared.Configuration;

namespace PulseFeed.Shared.Observability;

public static class PulseFeedMetrics
{
    public const string MeterName = "PulseFeed.Application";
    public static readonly Meter Meter = new(MeterName, "1.0.0");

    public static readonly Counter<long> KafkaMessagesProduced =
        Meter.CreateCounter<long>("pulsefeed_kafka_messages_produced_total", description: "Total Kafka messages produced");

    public static readonly Counter<long> KafkaMessagesConsumed =
        Meter.CreateCounter<long>("pulsefeed_kafka_messages_consumed_total", description: "Total Kafka messages consumed");

    public static readonly Histogram<double> KafkaProduceDuration =
        Meter.CreateHistogram<double>("pulsefeed_kafka_produce_duration_seconds", unit: "s", description: "Kafka produce latency");

    public static readonly Histogram<double> KafkaE2ELag =
        Meter.CreateHistogram<double>("pulsefeed_kafka_e2e_lag_seconds", unit: "s", description: "End-to-end Kafka event lag from producer timestamp to consumer");

    public static readonly Counter<long> GatewayRateLimiterRequests =
        Meter.CreateCounter<long>("gateway_rate_limiter_requests_total", description: "Gateway rate limiter decisions");

    public static readonly Counter<long> FeedRequests =
        Meter.CreateCounter<long>("feed_requests_total", description: "Feed service requests by strategy, cache hit, and fallback");

    public static readonly Counter<long> FeedRecSysFallbacks =
        Meter.CreateCounter<long>("feed_recsys_fallback_total", description: "Number of times FeedService fell back to Valkey heuristics");

    public static readonly Counter<long> CacheOperations =
        Meter.CreateCounter<long>("pulsefeed_cache_operations_total", description: "Valkey cache hit/miss counters");
}

public static class ObservabilityExtensions
{
    public static WebApplicationBuilder AddPulseFeedObservability(this WebApplicationBuilder builder, string serviceName)
    {
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole(opts =>
        {
            opts.IncludeScopes = true;
            opts.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
            opts.UseUtcTimestamp = true;
        });

        builder.Services.AddValidatedOptions<ObservabilityOptions>(ObservabilityOptions.SectionName);

        var obsConfig = builder.Configuration
            .GetSection(ObservabilityOptions.SectionName)
            .Get<ObservabilityOptions>() ?? new ObservabilityOptions();

        var activitySourceName = $"PulseFeed.{serviceName}";
        builder.Services.AddSingleton(new ActivitySource(activitySourceName));

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName: serviceName, serviceVersion: "1.0.0"))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(activitySourceName)
                    .AddAspNetCoreInstrumentation(opts =>
                    {
                        opts.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/metrics")
                                             && !ctx.Request.Path.StartsWithSegments("/health")
                                             && !ctx.Request.Path.StartsWithSegments("/swagger");
                    })
                    .AddHttpClientInstrumentation()
                    .AddOtlpExporter(otlp => otlp.Endpoint = new Uri(obsConfig.OtlpEndpoint));
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddMeter(PulseFeedMetrics.MeterName)
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddPrometheusExporter();
            });

        return builder;
    }

    public static WebApplication UsePulseFeedObservability(this WebApplication app, string serviceName)
    {
        app.MapPrometheusScrapingEndpoint("/metrics");
        app.MapGet("/health", () => Results.Ok(new
        {
            status = "healthy",
            service = serviceName,
            pod = Environment.GetEnvironmentVariable("HOSTNAME") ?? Environment.MachineName,
            timestamp = DateTime.UtcNow
        }))
        .WithTags("Health")
        .WithSummary("Service liveness and readiness probe");

        return app;
    }
}
