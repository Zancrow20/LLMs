using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Observability;
using StackExchange.Redis;

namespace FeedService.Infrastructure;

public sealed class FeedEventConsumerWorker(
    IOptions<KafkaOptions> kafkaOptions,
    IConnectionMultiplexer redis,
    ILogger<FeedEventConsumerWorker> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly string[] CachedStrategies = ["hybrid", "content", "cf", "svd", "popular", "category"];
    private readonly KafkaOptions _kafka = kafkaOptions.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = _kafka.BootstrapServers,
            GroupId = _kafka.ConsumerGroupId,
            AutoOffsetReset = AutoOffsetReset.Latest,
            EnableAutoCommit = true,
            AllowAutoCreateTopics = true
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var consumer = new ConsumerBuilder<string, string>(consumerConfig).Build();
                consumer.Subscribe([_kafka.InteractionsTopic, _kafka.ArticlesTopic]);
                logger.LogInformation(
                    "FeedEventConsumerWorker subscribed to {InteractionsTopic} and {ArticlesTopic} (group={GroupId})",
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

                        if (redis.IsConnected && evt.EventType != "impression")
                        {
                            var db = redis.GetDatabase();
                            foreach (var strategy in CachedStrategies)
                            {
                                await db.KeyDeleteAsync($"feed:{evt.UserId}:{strategy}:10");
                            }
                        }
                    }
                    else if (result.Topic == _kafka.ArticlesTopic)
                    {
                        var evt = JsonSerializer.Deserialize<ArticlePublishedEvent>(result.Message.Value, JsonOpts);
                        if (evt is null) continue;

                        RecordConsumeMetrics(_kafka.ArticlesTopic, evt.ProducedAt);

                        if (redis.IsConnected)
                        {
                            var ts = new DateTimeOffset(evt.PublishedAt).ToUnixTimeSeconds();
                            await redis.GetDatabase().SortedSetAddAsync("articles:fresh", evt.ArticleId, ts);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "FeedEventConsumerWorker error, retrying in 3s");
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
}
