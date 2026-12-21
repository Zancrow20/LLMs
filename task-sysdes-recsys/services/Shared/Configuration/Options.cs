using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;

namespace PulseFeed.Shared.Configuration;

public sealed class ObservabilityOptions
{
    public const string SectionName = "Observability";

    [Required]
    public string OtlpEndpoint { get; set; } = "http://otel-collector.observability.svc.cluster.local:4317";
}

public sealed class ValkeyOptions
{
    public const string SectionName = "Valkey";

    [Required]
    public string ConnectionString { get; set; } = "valkey.data.svc.cluster.local:6379,abortConnect=false";
}

public sealed class KafkaOptions
{
    public const string SectionName = "Kafka";

    [Required]
    public string BootstrapServers { get; set; } = "kafka.data.svc.cluster.local:9092";

    [Required]
    public string ArticlesTopic { get; set; } = "articles.published";

    [Required]
    public string InteractionsTopic { get; set; } = "user.interactions";

    public string ConsumerGroupId { get; set; } = "pulsefeed-consumer";
}

public sealed class PostgresOptions
{
    public const string SectionName = "Postgres";

    [Required]
    public string ConnectionString { get; set; } =
        "Host=postgres.data.svc.cluster.local;Port=5432;Database=pulsefeed;Username=pulsefeed;Password=pulsefeed_pass";
}

public sealed class MongoOptions
{
    public const string SectionName = "Mongo";

    [Required]
    public string ConnectionString { get; set; } = "mongodb://mongodb.data.svc.cluster.local:27017";

    [Required]
    public string DatabaseName { get; set; } = "pulsefeed_cold";
}

public sealed class DownstreamServicesOptions
{
    public const string SectionName = "DownstreamServices";

    [Required, Url]
    public string ArticleServiceUrl { get; set; } = "http://article-service.pulsefeed.svc.cluster.local:8080";

    [Required, Url]
    public string InteractionServiceUrl { get; set; } = "http://interaction-service.pulsefeed.svc.cluster.local:8080";

    [Required, Url]
    public string FeedServiceUrl { get; set; } = "http://feed-service.pulsefeed.svc.cluster.local:8080";

    [Required, Url]
    public string UserServiceUrl { get; set; } = "http://user-service.pulsefeed.svc.cluster.local:8080";

    [Required, Url]
    public string RecSysServiceUrl { get; set; } = "http://recsys-service.pulsefeed.svc.cluster.local:8000";

    [Range(1, 60)]
    public int HttpTimeoutSeconds { get; set; } = 3;
}

public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimit";

    [Range(1, 100000)]
    public int RequestsPerWindow { get; set; } = 120;

    [Range(1, 10000)]
    public int StrictRequestsPerWindow { get; set; } = 5;

    [Range(1, 3600)]
    public int WindowSeconds { get; set; } = 10;
}

public static class ConfigurationExtensions
{
    public static IServiceCollection AddValidatedOptions<TOptions>(
        this IServiceCollection services,
        string sectionName)
        where TOptions : class
    {
        services
            .AddOptions<TOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        return services;
    }
}
