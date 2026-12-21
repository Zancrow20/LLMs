FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Shared/PulseFeed.Shared.csproj Shared/
COPY FeedService/FeedService.csproj FeedService/
RUN dotnet restore FeedService/FeedService.csproj
COPY Shared/ Shared/
COPY FeedService/ FeedService/
RUN dotnet publish FeedService/FeedService.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "FeedService.dll"]
