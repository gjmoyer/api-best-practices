FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props nuget.config ./
COPY src/Gateway.Api/Gateway.Api.csproj src/Gateway.Api/
COPY src/Gateway.Api/packages.lock.json src/Gateway.Api/
COPY src/Gateway.Core/Gateway.Core.csproj src/Gateway.Core/
COPY src/Gateway.Core/packages.lock.json src/Gateway.Core/
COPY src/Gateway.Infrastructure/Gateway.Infrastructure.csproj src/Gateway.Infrastructure/
COPY src/Gateway.Infrastructure/packages.lock.json src/Gateway.Infrastructure/

RUN dotnet restore src/Gateway.Api/Gateway.Api.csproj --locked-mode

COPY src/Gateway.Api src/Gateway.Api
COPY src/Gateway.Core src/Gateway.Core
COPY src/Gateway.Infrastructure src/Gateway.Infrastructure

RUN dotnet publish src/Gateway.Api/Gateway.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble AS final
WORKDIR /app

RUN mkdir -p /data && chown -R "$APP_UID:$APP_UID" /data

COPY --from=build /app/publish .

USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "Gateway.Api.dll"]
