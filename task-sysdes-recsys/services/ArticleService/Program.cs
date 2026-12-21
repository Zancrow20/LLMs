using ArticleService.Infrastructure;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Npgsql;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Endpoints;
using PulseFeed.Shared.Observability;
using PulseFeed.Shared.Swagger;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.AddPulseFeedObservability("article-service");
builder.AddPulseFeedSwagger("PulseFeed ArticleService", "News articles catalog backed by PostgreSQL, Valkey cache, and Kafka EDA.");

builder.Services
    .AddValidatedOptions<PostgresOptions>(PostgresOptions.SectionName)
    .AddValidatedOptions<ValkeyOptions>(ValkeyOptions.SectionName)
    .AddValidatedOptions<KafkaOptions>(KafkaOptions.SectionName);

builder.Services.AddSingleton(sp =>
    NpgsqlDataSource.Create(sp.GetRequiredService<IOptions<PostgresOptions>>().Value.ConnectionString));

builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
    ConnectionMultiplexer.Connect(sp.GetRequiredService<IOptions<ValkeyOptions>>().Value.ConnectionString));

builder.Services.AddSingleton<IProducer<string, string>>(sp =>
{
    var kafka = sp.GetRequiredService<IOptions<KafkaOptions>>().Value;
    return new ProducerBuilder<string, string>(new ProducerConfig
    {
        BootstrapServers = kafka.BootstrapServers,
        Acks = Acks.Leader,
        LingerMs = 5,
        CompressionType = CompressionType.Snappy
    }).Build();
});

builder.Services.AddSingleton<ArticleRepository>();
builder.Services.AddSingleton<ArticleEventPublisher>();
builder.Services.AddHostedService<ArticleSchemaInitializer>();
builder.Services.AddEndpoints(typeof(Program).Assembly);

var app = builder.Build();

app.UsePulseFeedSwagger("ArticleService");
app.UsePulseFeedObservability("article-service");
app.MapEndpoints();

app.Run();
