# Nordic Events (Razor Pages) - container for Railway. Railway sets PORT; DATABASE_URL comes from its Postgres service.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY NordicEvents.slnx ./
COPY src/NordicEvents.Web/NordicEvents.Web.csproj src/NordicEvents.Web/
COPY tests/NordicEvents.Tests/NordicEvents.Tests.csproj tests/NordicEvents.Tests/
RUN dotnet restore NordicEvents.slnx
COPY . .
RUN dotnet test tests/NordicEvents.Tests -c Release --no-restore \
 && dotnet publish src/NordicEvents.Web -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
COPY db/2026-12-01-staff-speaker-profiles.sql /app/profile-schema.sql
COPY db/2026-12-02-event-documents.sql /app/event-documents-schema.sql
COPY db/2026-12-02-event-guides.sql /app/event-guides-schema.sql
COPY db/2026-12-02-offer-sheets.sql /app/offer-sheets-schema.sql
COPY db/2026-12-03-box-contents.sql /app/box-contents-schema.sql
ENV NORDIC_EVENTS_DOCUMENT_SCHEMA=/app/event-documents-schema.sql
ENV NORDIC_EVENTS_GUIDE_SCHEMA=/app/event-guides-schema.sql
ENV NORDIC_EVENTS_OFFER_SCHEMA=/app/offer-sheets-schema.sql
ENV NORDIC_EVENTS_BOX_SCHEMA=/app/box-contents-schema.sql
ENV ASPNETCORE_ENVIRONMENT=Production DOTNET_CLI_TELEMETRY_OPTOUT=1 NORDIC_EVENTS_PROFILE_SCHEMA=/app/profile-schema.sql
EXPOSE 8080
CMD ["sh", "-c", "ASPNETCORE_URLS=http://0.0.0.0:${PORT:-8080} exec dotnet NordicEvents.Web.dll"]
