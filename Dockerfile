FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/NotificationService.Core/NotificationService.Core.csproj src/NotificationService.Core/
COPY src/NotificationService.Infrastructure/NotificationService.Infrastructure.csproj src/NotificationService.Infrastructure/
COPY src/NotificationService.Api/NotificationService.Api.csproj src/NotificationService.Api/
COPY src/NotificationService.Worker/NotificationService.Worker.csproj src/NotificationService.Worker/
RUN dotnet restore src/NotificationService.Api/NotificationService.Api.csproj \
    && dotnet restore src/NotificationService.Worker/NotificationService.Worker.csproj
COPY src/ src/
RUN dotnet publish src/NotificationService.Api/NotificationService.Api.csproj -c Release --no-restore -o /out/api \
    && dotnet publish src/NotificationService.Worker/NotificationService.Worker.csproj -c Release --no-restore -o /out/worker

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=build /out/api .
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "NotificationService.Api.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS worker
WORKDIR /app
COPY --from=build /out/worker .
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "NotificationService.Worker.dll"]
