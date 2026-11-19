FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Server/Server.csproj Server/
COPY Shared/Shared.csproj Shared/
RUN dotnet restore Server/Server.csproj

COPY Server/ Server/
COPY Shared/ Shared/
RUN dotnet publish Server/Server.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime:8.0
WORKDIR /app
COPY --from=build /app/ ./
USER app
EXPOSE 5000/tcp
STOPSIGNAL SIGINT
ENTRYPOINT ["dotnet", "Server.dll"]
