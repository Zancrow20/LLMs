using MongoDB.Bson.Serialization.Attributes;

namespace InteractionService.Infrastructure;

public sealed class InteractionColdDoc
{
    [BsonId]
    public string EventId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string ArticleId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int DwellTimeSec { get; set; }
    public string RecommendationStrategy { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
    public DateTime ArchivedAt { get; set; }
}
