# syntax=docker/dockerfile:1

# Build
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/Hookline.Domain/Hookline.Domain.csproj src/Hookline.Domain/
COPY src/Hookline.Application/Hookline.Application.csproj src/Hookline.Application/
COPY src/Hookline.Infrastructure/Hookline.Infrastructure.csproj src/Hookline.Infrastructure/
COPY src/Hookline.Api/Hookline.Api.csproj src/Hookline.Api/

RUN dotnet restore src/Hookline.Api/Hookline.Api.csproj

COPY src/ src/
RUN dotnet publish src/Hookline.Api/Hookline.Api.csproj -c Release -o /app /p:UseAppHost=false

# Run
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true \
    Storage__DatabasePath=/tmp/hookline.db

EXPOSE 8080

COPY --from=build /app .

# The .NET 8 base image ships a non-root user; the SQLite file lives in /tmp because the
# container filesystem is read-only outside it on the platform this deploys to.
USER $APP_UID

ENTRYPOINT ["dotnet", "Hookline.Api.dll"]
