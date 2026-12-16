# Збірка з кореня репозиторію: docker build -t modesync-api .

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /repo

# Спершу лише файли проєктів, щоб restore кешувався окремим шаром
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ModeSync.Domain/ModeSync.Domain.csproj src/ModeSync.Domain/
COPY src/ModeSync.Application/ModeSync.Application.csproj src/ModeSync.Application/
COPY src/ModeSync.Infrastructure/ModeSync.Infrastructure.csproj src/ModeSync.Infrastructure/
COPY src/ModeSync.Jobs/ModeSync.Jobs.csproj src/ModeSync.Jobs/
COPY src/ModeSync.Api/ModeSync.Api.csproj src/ModeSync.Api/
RUN dotnet restore src/ModeSync.Api/ModeSync.Api.csproj

COPY .editorconfig ./
COPY src/ src/
RUN dotnet publish src/ModeSync.Api/ModeSync.Api.csproj -c $BUILD_CONFIGURATION -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
COPY --from=build /app .
# Сюди GeoIpUpdateJob кладе базу DB-IP (у compose — том geoip)
RUN mkdir -p /app/data && chown $APP_UID /app/data
# Непривілейований користувач з базового образу .NET
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "ModeSync.Api.dll"]
