FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props nuget.config ./
COPY src/Upstream.Api/Upstream.Api.csproj src/Upstream.Api/
COPY src/Upstream.Api/packages.lock.json src/Upstream.Api/

RUN dotnet restore src/Upstream.Api/Upstream.Api.csproj --locked-mode

COPY src/Upstream.Api src/Upstream.Api

RUN dotnet publish src/Upstream.Api/Upstream.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled AS final
WORKDIR /app

COPY --from=build /app/publish .

USER $APP_UID
EXPOSE 8443

ENTRYPOINT ["dotnet", "Upstream.Api.dll"]
