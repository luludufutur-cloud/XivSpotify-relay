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
ENTRYPOINT ["dotnet", "SyncRelay.dll"]
