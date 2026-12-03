FROM mcr.microsoft.com/dotnet/sdk:10.0.404-noble AS build
WORKDIR /source
COPY global.json ./
COPY backend/Directory.Build.props backend/Directory.Packages.props ./backend/
COPY backend/src/Inventory.Api/Inventory.Api.csproj backend/src/Inventory.Api/packages.lock.json ./backend/src/Inventory.Api/
COPY backend/src/Inventory.Application/Inventory.Application.csproj backend/src/Inventory.Application/packages.lock.json ./backend/src/Inventory.Application/
COPY backend/src/Inventory.Domain/Inventory.Domain.csproj backend/src/Inventory.Domain/packages.lock.json ./backend/src/Inventory.Domain/
COPY backend/src/Inventory.Infrastructure/Inventory.Infrastructure.csproj backend/src/Inventory.Infrastructure/packages.lock.json ./backend/src/Inventory.Infrastructure/
RUN dotnet restore backend/src/Inventory.Api/Inventory.Api.csproj --locked-mode
COPY backend/src ./backend/src
RUN dotnet publish backend/src/Inventory.Api/Inventory.Api.csproj --no-restore -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble
WORKDIR /app
COPY --from=build /app ./
RUN install -d -m 0700 -o "$APP_UID" /home/app/.ims-local-keys
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Inventory.Api.dll"]
