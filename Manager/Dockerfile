# --- FRONT BUILD ---
FROM node:22-alpine AS webbuild
WORKDIR /web
COPY Manager/Web/package*.json ./
RUN npm ci
COPY Manager/Web .
RUN npm run build

# --- API BUILD & PUBLISH ---
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY Manager/Api/*.csproj Manager/Api/
COPY Manager/Abstraction/*.csproj Manager/Abstraction/
COPY Manager/Database/*.csproj Manager/Database/
COPY Shared/Abstraction/*.csproj Shared/Abstraction/

RUN dotnet restore Manager/Api/Manager.Api.csproj

COPY Manager/Api Manager/Api
COPY Manager/Abstraction Manager/Abstraction
COPY Manager/Database Manager/Database
COPY Shared/Abstraction Shared/Abstraction
ARG APP_VERSION=0.0.0-dev
RUN dotnet publish Manager/Api/Manager.Api.csproj -c Release -o /app/publish /p:UseAppHost=false /p:InformationalVersion=${APP_VERSION}

# --- RUNTIME ---
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
ENV TZ=Europe/Warsaw ASPNETCORE_URLS=http://+:5033 ASPNETCORE_ENVIRONMENT=Production DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false
RUN apt-get update && apt-get install -y tzdata wget tini && rm -rf /var/lib/apt/lists/*
# The Development settings use the relative path data/fs_manager.db (for dotnet run from source). This link
# points it at the /data volume, so ASPNETCORE_ENVIRONMENT=Development (e.g. for Swagger) uses the same
# database. /data itself is not created: without a volume the database still fails to open instead of
# living unnoticed in the container layer.
RUN ln -s /data /app/data
COPY --from=webbuild /web/dist ./wwwroot
COPY --from=build /app/publish .
EXPOSE 5033
# tini runs as PID 1 and starts dotnet as its child. Without it, a startup failure (invalid configuration,
# no database volume) leaves dotnet hanging as PID 1: the kernel ignores the abort signal for PID 1, so the
# container shows "running" instead of exiting and is never restarted. -s keeps tini quiet when it is not
# PID 1 itself (e.g. with docker run --init).
ENTRYPOINT ["tini", "-s", "--", "dotnet", "Wookashi.FeatureSwitcher.Manager.Api.dll"]
