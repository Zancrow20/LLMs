namespace PulseFeed.Shared.Contracts;

public record ArticleDto(
    string ArticleId,
    string Title,
    string Abstract,
    string Category,
    string Subcategory,
    string Author,
    List<string> Tags,
    DateTime PublishedAt);

public record CreateArticleRequest(
    string? ArticleId,
    string Title,
    string Abstract,
    string Category,
    string Subcategory,
    string? Author,
    List<string>? Tags,
    DateTime? PublishedAt);

public record BatchCreateArticlesRequest(List<CreateArticleRequest> Articles);

public record ArticlePublishedEvent(
    string EventId,
    string ArticleId,
    string Title,
    string Abstract,
    string Category,
    string Subcategory,
    string Author,
    List<string> Tags,
    DateTime PublishedAt,
    DateTime ProducedAt);

public record CreateInteractionRequest(
    string UserId,
    string ArticleId,
    string EventType, // impression | click | read_complete | like | bookmark
    string? Category,
    int DwellTimeSec = 0,
    string? RecommendationStrategy = null);

public record UserInteractionEvent(
    string EventId,
    string UserId,
    string ArticleId,
    string EventType,
    string Category,
    int DwellTimeSec,
    string RecommendationStrategy,
    DateTime Timestamp);

public record RecSysItemScore(
    string ArticleId,
    double Score,
    string Reason);

public record RecSysRecommendResponse(
    string UserId,
    string StrategyRequested,
    string StrategyUsed,
    bool IsColdStart,
    double InferenceMs,
    List<RecSysItemScore> Items);

public record FeedItemDto(
    string ArticleId,
    string Title,
    string Abstract,
    string Category,
    string Subcategory,
    string Author,
    DateTime PublishedAt,
    double Score,
    string Reason);

public record FeedResponse(
    string UserId,
    string StrategyRequested,
    string StrategyUsed,
    bool CacheHit,
    bool FallbackUsed,
    string? FallbackReason,
    List<FeedItemDto> Items);
