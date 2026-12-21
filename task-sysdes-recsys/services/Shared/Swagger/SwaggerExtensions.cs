using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi.Models;

namespace PulseFeed.Shared.Swagger;

public static class SwaggerExtensions
{
    public static WebApplicationBuilder AddPulseFeedSwagger(
        this WebApplicationBuilder builder,
        string title,
        string description,
        string version = "v1")
    {
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(opts =>
        {
            opts.SwaggerDoc(version, new OpenApiInfo
            {
                Title = title,
                Version = version,
                Description = description
            });
        });
        return builder;
    }

    public static WebApplication UsePulseFeedSwagger(
        this WebApplication app,
        string documentName,
        string version = "v1")
    {
        app.UseSwagger();
        app.UseSwaggerUI(opts =>
        {
            opts.SwaggerEndpoint($"/swagger/{version}/swagger.json", $"{documentName} ({version})");
            opts.RoutePrefix = "swagger";
            opts.DocumentTitle = $"{documentName} — Swagger UI";
        });
        return app;
    }
}
