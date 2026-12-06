# Build with the .NET 10 SDK, run on the smaller ASP.NET runtime image.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY src/HelpdeskApi/HelpdeskApi.csproj src/HelpdeskApi/
RUN dotnet restore src/HelpdeskApi/HelpdeskApi.csproj
COPY src/ src/
COPY sql/ sql/
RUN dotnet publish src/HelpdeskApi/HelpdeskApi.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The runtime image already runs as the non-root "app" user and listens on 8080.
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "HelpdeskApi.dll"]
