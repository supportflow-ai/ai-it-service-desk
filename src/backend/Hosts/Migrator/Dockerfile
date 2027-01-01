FROM mcr.microsoft.com/dotnet/sdk:10.0.300 AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
# Chỉ chép csproj và lock file trước để tận dụng cache của bước restore.
COPY src/backend/BuildingBlocks/SharedKernel/ServiceDesk.SharedKernel.csproj src/backend/BuildingBlocks/SharedKernel/packages.lock.json src/backend/BuildingBlocks/SharedKernel/
COPY src/backend/BuildingBlocks/SharedKernel.Web/ServiceDesk.SharedKernel.Web.csproj src/backend/BuildingBlocks/SharedKernel.Web/packages.lock.json src/backend/BuildingBlocks/SharedKernel.Web/
COPY src/backend/Modules/AIAssistance/ServiceDesk.Modules.AIAssistance.csproj src/backend/Modules/AIAssistance/packages.lock.json src/backend/Modules/AIAssistance/
COPY src/backend/Modules/Identity/ServiceDesk.Modules.Identity.csproj src/backend/Modules/Identity/packages.lock.json src/backend/Modules/Identity/
COPY src/backend/Modules/Knowledge/ServiceDesk.Modules.Knowledge.csproj src/backend/Modules/Knowledge/packages.lock.json src/backend/Modules/Knowledge/
COPY src/backend/Modules/Notifications/ServiceDesk.Modules.Notifications.csproj src/backend/Modules/Notifications/packages.lock.json src/backend/Modules/Notifications/
COPY src/backend/Modules/Ticketing/ServiceDesk.Modules.Ticketing.csproj src/backend/Modules/Ticketing/packages.lock.json src/backend/Modules/Ticketing/
COPY src/backend/Hosts/Api/ServiceDesk.Api.csproj src/backend/Hosts/Api/packages.lock.json src/backend/Hosts/Api/
COPY src/backend/Hosts/Migrator/ServiceDesk.Migrator.csproj src/backend/Hosts/Migrator/packages.lock.json src/backend/Hosts/Migrator/
COPY src/backend/Platform/ServiceDesk.Platform.csproj src/backend/Platform/packages.lock.json src/backend/Platform/
COPY src/backend/Hosts/Worker/ServiceDesk.Worker.csproj src/backend/Hosts/Worker/packages.lock.json src/backend/Hosts/Worker/
RUN dotnet restore src/backend/Hosts/Migrator/ServiceDesk.Migrator.csproj --locked-mode
COPY src/backend/ src/backend/
RUN dotnet publish src/backend/Hosts/Migrator/ServiceDesk.Migrator.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.8 AS runtime

WORKDIR /app

# Required by PostgreSQL Npgsql GSSAPI runtime dependency.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*

USER $APP_UID

COPY --from=build /app/publish .

ENTRYPOINT ["dotnet", "ServiceDesk.Migrator.dll"]
