using Confluent.Kafka;
using InteractionService.Infrastructure;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Endpoints;
using PulseFeed.Shared.Observability;
using PulseFeed.Shared.Swagger;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.AddPulseFeedObservability("interaction-service");
builder.AddPulseFeedSwagger("PulseFeed InteractionService", "User interaction ingestion (Kafka EDA), Valkey real-time signals, and MongoDB cold archive analytics.");

builder.Services
    .AddValidatedOptions<MongoOptions>(MongoOptions.SectionName)
    .AddValidatedOptions<ValkeyOptions>(ValkeyOptions.SectionName)
    .AddValidatedOptions<KafkaOptions>(KafkaOptions.SectionName);

builder.Services.AddSingleton<IMongoClient>(sp =>
    new MongoClient(sp.GetRequiredService<IOptions<MongoOptions>>().Value.ConnectionString));

builder.Services.AddSingleton(sp =>
{
    var mongoOpts = sp.GetRequiredService<IOptions<MongoOptions>>().Value;
    return sp.GetRequiredService<IMongoClient>().GetDatabase(mongoOpts.DatabaseName);
});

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

builder.Services.AddHostedService<KafkaColdArchiverWorker>();
builder.Services.AddEndpoints(typeof(Program).Assembly);

var app = builder.Build();

app.UsePulseFeedSwagger("InteractionService");
app.UsePulseFeedObservability("interaction-service");
app.MapEndpoints();

app.Run();
