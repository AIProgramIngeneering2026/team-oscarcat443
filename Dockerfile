FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/Oscar.Sla.Api/*.csproj src/Oscar.Sla.Api/
COPY src/Oscar.Sla.Application/*.csproj src/Oscar.Sla.Application/
COPY src/Oscar.Sla.Core/*.csproj src/Oscar.Sla.Core/
COPY src/Oscar.Sla.Infrastructure/*.csproj src/Oscar.Sla.Infrastructure/
RUN dotnet restore src/Oscar.Sla.Api
COPY src/ src/
RUN dotnet publish src/Oscar.Sla.Api -c Release --no-restore -p:OpenApiGenerateDocuments=false -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Oscar.Sla.Api.dll"]
