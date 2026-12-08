# The CSCMasterPro API for the server (docs/deploy-vps.md). Build context is the repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore first, from just the project files, so this layer is cached until a package changes.
COPY backend/src/CSCMasterPro.Api/CSCMasterPro.Api.csproj backend/src/CSCMasterPro.Api/
COPY backend/src/CSCMasterPro.Domain/CSCMasterPro.Domain.csproj backend/src/CSCMasterPro.Domain/
COPY backend/src/CSCMasterPro.Infrastructure/CSCMasterPro.Infrastructure.csproj backend/src/CSCMasterPro.Infrastructure/
RUN dotnet restore backend/src/CSCMasterPro.Api/CSCMasterPro.Api.csproj
COPY backend/src/CSCMasterPro.Api/ backend/src/CSCMasterPro.Api/
COPY backend/src/CSCMasterPro.Domain/ backend/src/CSCMasterPro.Domain/
COPY backend/src/CSCMasterPro.Infrastructure/ backend/src/CSCMasterPro.Infrastructure/
WORKDIR /src/backend/src/CSCMasterPro.Api
RUN dotnet publish CSCMasterPro.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
# Images are drawn with SkiaSharp (native library from its NuGet package); libfontconfig1 is
# only a courtesy for its font lookups. No OCR language files and no browser are installed:
# on a server the Shop Agent reads the ID images on the shop PC, and the e-Sevai robot
# (Playwright + Edge) is not available here yet (docs/deploy-vps.md, "What does not run on the server").
# libgssapi-krb5-2: the PostgreSQL driver (Npgsql) looks for it at start-up and prints
# "Cannot load library libgssapi_krb5.so.2" without it (harmless, but noisy).
RUN apt-get update \
    && apt-get install -y --no-install-recommends libfontconfig1 libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app/publish .
# The Shop Agent installer admins download on Config > Storage (put here by the GitHub build;
# a local build without it still works, the page then says it is not on this server yet).
COPY backend/src/CSCMasterPro.Api/agent-installer/ /app/agent-installer/
# /app/data holds the encryption keys and files: a volume (docker-compose.yml), backed up with the database.
RUN mkdir -p /app/data
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "CSCMasterPro.Api.dll"]
