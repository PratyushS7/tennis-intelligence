FROM mcr.microsoft.com/dotnet/sdk:10.0 AS source
WORKDIR /src
COPY TennisIntelligence.csproj .
RUN dotnet restore TennisIntelligence.csproj
COPY . .

FROM source AS tests
RUN dotnet build TennisIntelligence.Tests/TennisIntelligence.Tests.csproj -c Release
ENTRYPOINT ["dotnet", "test", "TennisIntelligence.Tests/TennisIntelligence.Tests.csproj", "-c", "Release", "--no-build"]

FROM source AS publish
RUN dotnet publish TennisIntelligence.csproj -c Release --no-restore -o /app/publish -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=publish /app/publish .
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production
USER $APP_UID
ENTRYPOINT ["dotnet", "TennisIntelligence.dll"]
