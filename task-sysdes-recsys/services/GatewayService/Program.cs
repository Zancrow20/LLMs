using GatewayService.Middleware;
using Microsoft.Extensions.Options;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Endpoints;
using PulseFeed.Shared.Observability;
using PulseFeed.Shared.Swagger;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.AddPulseFeedObservability("gateway-service");
builder.AddPulseFeedSwagger("PulseFeed API Gateway", "Unified L7 entry point (YARP), distributed Valkey Rate Limiter, and aggregated OpenAPI portal for all PulseFeed microservices.");

builder.Services
    .AddValidatedOptions<ValkeyOptions>(ValkeyOptions.SectionName)
    .AddValidatedOptions<RateLimitOptions>(RateLimitOptions.SectionName)
    .AddValidatedOptions<DownstreamServicesOptions>(DownstreamServicesOptions.SectionName);

builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
    ConnectionMultiplexer.Connect(sp.GetRequiredService<IOptions<ValkeyOptions>>().Value.ConnectionString));

builder.Services.AddTransient<ValkeyRateLimitingMiddleware>();
builder.Services.AddHttpClient("swagger-proxy", client => client.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
builder.Services.AddEndpoints(typeof(Program).Assembly);

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI(opts =>
{
    opts.SwaggerEndpoint("/swagger/docs/feed.json", "FeedService (C# .NET 8)");
    opts.SwaggerEndpoint("/swagger/docs/articles.json", "ArticleService (C# .NET 8)");
    opts.SwaggerEndpoint("/swagger/docs/users.json", "UserService (C# .NET 8)");
    opts.SwaggerEndpoint("/swagger/docs/interactions.json", "InteractionService (C# .NET 8)");
    opts.SwaggerEndpoint("/swagger/docs/recsys.json", "RecSysService (Python FastAPI)");
    opts.SwaggerEndpoint("/swagger/v1/swagger.json", "GatewayService (Health / Entry)");
    opts.RoutePrefix = "swagger";
    opts.DocumentTitle = "PulseFeed — Unified Microservices Swagger UI";
});

app.UsePulseFeedObservability("gateway-service");
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/reader", () => Results.Redirect("/reader.html")).ExcludeFromDescription();
app.UseMiddleware<ValkeyRateLimitingMiddleware>();
app.MapEndpoints();
app.MapReverseProxy();

app.Run();
