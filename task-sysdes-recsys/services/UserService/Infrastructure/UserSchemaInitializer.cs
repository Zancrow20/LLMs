using Npgsql;

namespace UserService.Infrastructure;

public sealed class UserSchemaInitializer(NpgsqlDataSource db, ILogger<UserSchemaInitializer> logger) : IHostedService
{
    private const string SchemaDdl = """
        CREATE TABLE IF NOT EXISTS users (
            user_id TEXT PRIMARY KEY,
            display_name TEXT NOT NULL,
            email TEXT NOT NULL DEFAULT '',
            preferred_categories TEXT[] NOT NULL DEFAULT '{}',
            created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
            updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );
        CREATE INDEX IF NOT EXISTS idx_users_created_at ON users (created_at DESC);

        INSERT INTO users (user_id, display_name, email, preferred_categories)
        VALUES ('U10197', 'User', 'user@pulsefeed.local', ARRAY['news', 'sports', 'finance'])
        ON CONFLICT (user_id) DO NOTHING;
        """;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 15; attempt++)
        {
            try
            {
                await using var cmd = db.CreateCommand(SchemaDdl);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
                logger.LogInformation("PostgreSQL users schema ensured");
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
