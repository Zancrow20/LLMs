using Npgsql;

namespace ArticleService.Infrastructure;

public sealed class ArticleSchemaInitializer(NpgsqlDataSource db, ILogger<ArticleSchemaInitializer> logger)
    : IHostedService
{
    private const string SchemaDdl = """
        CREATE TABLE IF NOT EXISTS articles (
            article_id TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            abstract TEXT NOT NULL DEFAULT '',
            category TEXT NOT NULL,
            subcategory TEXT NOT NULL DEFAULT '',
            author TEXT NOT NULL DEFAULT 'editorial',
            tags TEXT[] NOT NULL DEFAULT '{}',
            published_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );
        CREATE INDEX IF NOT EXISTS idx_articles_category_published ON articles (category, published_at DESC);
        CREATE INDEX IF NOT EXISTS idx_articles_published ON articles (published_at DESC);
        """;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 15; attempt++)
        {
            try
            {
                await using var cmd = db.CreateCommand(SchemaDdl);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
                logger.LogInformation("PostgreSQL articles schema ensured");
                return;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Waiting for PostgreSQL (attempt {Attempt}/15)", attempt);
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
