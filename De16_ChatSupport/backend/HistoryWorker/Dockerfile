# Build context: thư mục backend/  (xem docker-compose.yml)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY Shared/Shared.csproj Shared/
COPY HistoryWorker/HistoryWorker.csproj HistoryWorker/
RUN dotnet restore HistoryWorker/HistoryWorker.csproj
COPY Shared/ Shared/
COPY HistoryWorker/ HistoryWorker/
RUN dotnet publish HistoryWorker/HistoryWorker.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS final
WORKDIR /app
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=true
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "ChatSupport.HistoryWorker.dll"]
