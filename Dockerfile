# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/ src/
RUN dotnet restore src/Monteverso.Api/Monteverso.Api.csproj
RUN dotnet publish src/Monteverso.Api/Monteverso.Api.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# Persistent data; mount volumes here. Avatars/banners use the default Storage:AvatarDirectory
# (ContentRoot/App_Data/avatars) and Data Protection keys use $HOME/.aspnet/DataProtection-Keys.
RUN mkdir -p /app/App_Data/avatars /home/app/.aspnet/DataProtection-Keys \
    && chown -R "$APP_UID" /app/App_Data /home/app/.aspnet
COPY --from=build /app/ ./
USER $APP_UID
ENV HOME=/home/app \
    ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Monteverso.Api.dll"]
