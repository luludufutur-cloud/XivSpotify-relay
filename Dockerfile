FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY SyncRelay.csproj ./
RUN dotnet restore
COPY . .
RUN dotnet publish -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
# Render sets $PORT itself; Program.cs reads it and binds to 0.0.0.0:$PORT.
# Render's free-tier containers have a very low inotify instance limit, and
# ASP.NET Core's default config system watches appsettings.json for changes
# via FileSystemWatcher -- on Render that watcher fails to register with
# "The configured user limit (128) on the number of inotify instances has
# been reached", which is an unhandled exception that crashes the process
# right at startup (a permanent crash-loop, seen as intermittent 502s).
# This relay never reloads its config at runtime anyway, so just disable it.
ENV DOTNET_hostBuilder__reloadConfigOnChange=false
ENTRYPOINT ["dotnet", "SyncRelay.dll"]
