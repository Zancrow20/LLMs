using FeedService.Infrastructure;
using Microsoft.Extensions.Options;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Endpoints;
using PulseFeed.Shared.Observability;
using PulseFeed.Shared.Swagger;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.AddPulseFeedObservability("feed-service");
builder.AddPulseFeedSwagger("PulseFeed FeedService", "Personalized news feed orchestration, Valkey cache-aside, Kafka cache invalidation, and graceful RecSys fallback.");

builder.Services
    .AddValidatedOptions<ValkeyOptions>(ValkeyOptions.SectionName)
    .AddValidatedOptions<KafkaOptions>(KafkaOptions.SectionName)
    .AddValidatedOptions<DownstreamServicesOptions>(DownstreamServicesOptions.SectionName);

builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
    ConnectionMultiplexer.Connect(sp.GetRequiredService<IOptions<ValkeyOptions>>().Value.ConnectionString));

builder.Services.AddHttpClient<RecSysClient>((sp, client) =>
{
    var opts = sp.GetRequiredService<IOptions<DownstreamServicesOptions>>().Value;
    client.BaseAddress = new Uri(opts.RecSysServiceUrl);
    client.Timeout = TimeSpan.FromSeconds(opts.HttpTimeoutSeconds);
});

builder.Services.AddHttpClient<ArticleCatalogClient>((sp, client) =>
{
    var opts = sp.GetRequiredService<IOptions<DownstreamServicesOptions>>().Value;
    client.BaseAddress = new Uri(opts.ArticleServiceUrl);
    client.Timeout = TimeSpan.FromSeconds(opts.HttpTimeoutSeconds);
});

builder.Services.AddSingleton<ValkeyFallbackProvider>();
builder.Services.AddHostedService<FeedEventConsumerWorker>();
builder.Services.AddEndpoints(typeof(Program).Assembly);

var app = builder.Build();

app.UsePulseFeedSwagger("FeedService");
app.UsePulseFeedObservability("feed-service");
app.MapEndpoints();

app.Run();
