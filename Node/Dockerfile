# --- API BUILD & PUBLISH ---
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY Node/Api/*.csproj Node/Api/
COPY Node/Abstraction/*.csproj Node/Abstraction/
COPY Node/Database/*.csproj Node/Database/
COPY Shared/Abstraction/*.csproj Shared/Abstraction/

RUN dotnet restore Node/Api/Node.Api.csproj

COPY Node/Api Node/Api
COPY Node/Abstraction Node/Abstraction
COPY Node/Database Node/Database
COPY Shared/Abstraction Shared/Abstraction
ARG APP_VERSION=0.0.0-dev
RUN dotnet publish Node/Api/Node.Api.csproj -c Release -o /app/publish /p:UseAppHost=false /p:InformationalVersion=${APP_VERSION}

# --- RUNTIME ---
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
ENV TZ=Europe/Warsaw ASPNETCORE_URLS=http://+:5216 ASPNETCORE_ENVIRONMENT=Production DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false
RUN apt-get update && apt-get install -y tzdata wget tini && rm -rf /var/lib/apt/lists/*
# The Development settings use the relative path data/fs_node.db (for dotnet run from source). This link
# points it at the /data volume, so ASPNETCORE_ENVIRONMENT=Development (e.g. for Swagger) uses the same
# database. /data itself is not created: without a volume the database still fails to open instead of
# living unnoticed in the container layer.
RUN ln -s /data /app/data
COPY --from=build /app/publish .
EXPOSE 5216
HEALTHCHECK --interval=10s --timeout=3s --retries=5 CMD wget -qO- http://localhost:5216/health/live || exit 1
# tini runs as PID 1 and starts dotnet as its child. Without it, a startup failure (invalid configuration,
# no database volume) leaves dotnet hanging as PID 1: the kernel ignores the abort signal for PID 1, so the
# container shows "running" instead of exiting and is never restarted. -s keeps tini quiet when it is not
# PID 1 itself (e.g. with docker run --init).
ENTRYPOINT ["tini", "-s", "--", "dotnet", "Wookashi.FeatureSwitcher.Node.Api.dll"]
