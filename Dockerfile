FROM node:24.22.3-bookworm-slim AS web-build
WORKDIR /src/web
COPY src/web/package.json src/web/package-lock.json ./
RUN npm ci
COPY src/web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.404-noble AS api-build
WORKDIR /project
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/backend/ src/backend/
RUN dotnet restore src/backend/LedgerLens.Api/LedgerLens.Api.csproj --locked-mode
RUN dotnet publish src/backend/LedgerLens.Api/LedgerLens.Api.csproj --configuration Release --no-restore --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble AS runtime
WORKDIR /app
COPY --from=api-build /publish/ ./
COPY --from=web-build /src/web/dist/ ./wwwroot/
USER $APP_UID
RUN install -d -m 0700 /home/app/.aspnet/DataProtection-Keys
EXPOSE 8080
ENTRYPOINT ["dotnet", "LedgerLens.Api.dll"]
