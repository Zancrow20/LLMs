using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Observability;
using StackExchange.Redis;

namespace InteractionService.Infrastructure;

public sealed class KafkaColdArchiverWorker(
    IOptions<KafkaOptions> kafkaOptions,
    IMongoDatabase mongo,
    IConnectionMultiplexer redis,
    ILogger<KafkaColdArchiverWorker> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly KafkaOptions _kafka = kafkaOptions.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await EnsureMongoIndexesAsync(stoppingToken);

        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = _kafka.BootstrapServers,
            GroupId = _kafka.ConsumerGroupId,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = true,
            AllowAutoCreateTopics = true
        };

        var interactionsCol = mongo.GetCollection<InteractionColdDoc>("interactions_cold");
        var articlesCol = mongo.GetCollection<BsonDocument>("articles_cold");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var consumer = new ConsumerBuilder<string, string>(consumerConfig).Build();
                consumer.Subscribe([_kafka.InteractionsTopic, _kafka.ArticlesTopic]);
                logger.LogInformation(
                    "KafkaColdArchiverWorker subscribed to {InteractionsTopic} and {ArticlesTopic} (group={GroupId})",
                    _kafka.InteractionsTopic, _kafka.ArticlesTopic, _kafka.ConsumerGroupId);

                while (!stoppingToken.IsCancellationRequested)
                {
                    var result = consumer.Consume(TimeSpan.FromMilliseconds(500));
                    if (result?.Message?.Value is null) continue;

                    if (result.Topic == _kafka.InteractionsTopic)
                    {
                        var evt = JsonSerializer.Deserialize<UserInteractionEvent>(result.Message.Value, JsonOpts);
                        if (evt is null) continue;

                        RecordConsumeMetrics(_kafka.InteractionsTopic, evt.Timestamp);

                        var doc = new InteractionColdDoc
                        {
                            EventId = evt.EventId,
                            UserId = evt.UserId,
                            ArticleId = evt.ArticleId,
                            EventType = evt.EventType,
                            Category = evt.Category,
                            DwellTimeSec = evt.DwellTimeSec,
                            RecommendationStrategy = evt.RecommendationStrategy,
                            Timestamp = evt.Timestamp,
                            ArchivedAt = DateTime.UtcNow
                        };

                        await interactionsCol.ReplaceOneAsync(
                            d => d.EventId == doc.EventId,
                            doc,
                            new ReplaceOptions { IsUpsert = true },
                            stoppingToken);

                        await UpdateValkeySignalsAsync(evt);
                    }
                    else if (result.Topic == _kafka.ArticlesTopic)
                    {
                        var evt = JsonSerializer.Deserialize<ArticlePublishedEvent>(result.Message.Value, JsonOpts);
                        if (evt is null) continue;

                        RecordConsumeMetrics(_kafka.ArticlesTopic, evt.ProducedAt);

                        var bson = new BsonDocument
                        {
                            ["_id"] = evt.ArticleId,
                            ["title"] = evt.Title,
                            ["category"] = evt.Category,
                            ["subcategory"] = evt.Subcategory,
                            ["author"] = evt.Author,
                            ["publishedAt"] = evt.PublishedAt,
                            ["archivedAt"] = DateTime.UtcNow
                        };

                        await articlesCol.ReplaceOneAsync(
                            Builders<BsonDocument>.Filter.Eq("_id", evt.ArticleId),
                            bson,
                            new ReplaceOptions { IsUpsert = true },
                            stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "KafkaColdArchiverWorker encountered error, retrying in 3s");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private void RecordConsumeMetrics(string topic, DateTime producedAt)
    {
        var lagSec = Math.Max(0, (DateTime.UtcNow - producedAt).TotalSeconds);
        PulseFeedMetrics.KafkaE2ELag.Record(lagSec,
            new KeyValuePair<string, object?>("topic", topic),
            new KeyValuePair<string, object?>("consumer_group", _kafka.ConsumerGroupId));
        PulseFeedMetrics.KafkaMessagesConsumed.Add(1,
            new KeyValuePair<string, object?>("topic", topic),
            new KeyValuePair<string, object?>("consumer_group", _kafka.ConsumerGroupId));
    }

    private async Task UpdateValkeySignalsAsync(UserInteractionEvent evt)
    {
        if (!redis.IsConnected) return;
        if (evt.EventType is "unlike" or "unbookmark") return;
        try
        {
            var db = redis.GetDatabase();
            var weight = evt.EventType switch
            {
                "read_complete" => 3.0,
                "bookmark" => 2.5,
                "like" => 2.0,
                "click" => 1.0,
                _ => 0.2
            };

            if (evt.EventType != "impression")
            {
                var recentKey = $"user:{evt.UserId}:recent";
                await db.ListLeftPushAsync(recentKey, evt.ArticleId);
                await db.ListTrimAsync(recentKey, 0, 49);
                await db.KeyExpireAsync(recentKey, TimeSpan.FromDays(7));
            }

            await db.SortedSetIncrementAsync("trending:articles", evt.ArticleId, weight);
            await db.SortedSetIncrementAsync($"category:{evt.Category}:popular", evt.ArticleId, weight);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Valkey signal update failed for event {EventId}", evt.EventId);
        }
    }

    private async Task EnsureMongoIndexesAsync(CancellationToken ct)
    {
        for (var i = 0; i < 10; i++)
        {
            try
            {
                var col = mongo.GetCollection<InteractionColdDoc>("interactions_cold");
                var idx1 = new CreateIndexModel<InteractionColdDoc>(
                    Builders<InteractionColdDoc>.IndexKeys.Ascending(d => d.UserId).Descending(d => d.Timestamp));
                var idx2 = new CreateIndexModel<InteractionColdDoc>(
                    Builders<InteractionColdDoc>.IndexKeys.Ascending(d => d.Category).Ascending(d => d.EventType));
                await col.Indexes.CreateManyAsync([idx1, idx2], ct);
                logger.LogInformation("MongoDB cold storage indexes ensured");
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Waiting for MongoDB ({Attempt}/10)", i + 1);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }
}
