# Образ сервиса для распределённого режима: один образ на все роли, роль задаёт переменная Node__Role.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish AspectService.API/AspectService.API.csproj --configuration Release --output /app

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
# История и изменённые настройки - в /app/data (тома в docker-compose.yml).
ENTRYPOINT ["dotnet", "AspectService.API.dll"]
