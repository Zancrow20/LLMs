using Microsoft.Extensions.Options;
using Npgsql;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Endpoints;
using PulseFeed.Shared.Observability;
using PulseFeed.Shared.Swagger;
using StackExchange.Redis;
using UserService.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddPulseFeedObservability("user-service");
builder.AddPulseFeedSwagger("PulseFeed UserService", "Reader profiles directory backed by PostgreSQL and Valkey cache-aside.");

builder.Services
    .AddValidatedOptions<PostgresOptions>(PostgresOptions.SectionName)
    .AddValidatedOptions<ValkeyOptions>(ValkeyOptions.SectionName);

builder.Services.AddSingleton(sp =>
    NpgsqlDataSource.Create(sp.GetRequiredService<IOptions<PostgresOptions>>().Value.ConnectionString));

builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
    ConnectionMultiplexer.Connect(sp.GetRequiredService<IOptions<ValkeyOptions>>().Value.ConnectionString));

builder.Services.AddSingleton<UserRepository>();
builder.Services.AddHostedService<UserSchemaInitializer>();
builder.Services.AddEndpoints(typeof(Program).Assembly);

var app = builder.Build();

app.UsePulseFeedSwagger("UserService");
app.UsePulseFeedObservability("user-service");
app.MapEndpoints();

app.Run();
