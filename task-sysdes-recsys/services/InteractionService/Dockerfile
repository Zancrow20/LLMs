FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Shared/PulseFeed.Shared.csproj Shared/
COPY InteractionService/InteractionService.csproj InteractionService/
RUN dotnet restore InteractionService/InteractionService.csproj
COPY Shared/ Shared/
COPY InteractionService/ InteractionService/
RUN dotnet publish InteractionService/InteractionService.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "InteractionService.dll"]
