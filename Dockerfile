FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["AI_Travel_Inspector/AI Travel Inspector.csproj", "AI_Travel_Inspector/"]
RUN dotnet restore "AI_Travel_Inspector/AI Travel Inspector.csproj"

COPY AI_Travel_Inspector/ AI_Travel_Inspector/
RUN dotnet publish "AI_Travel_Inspector/AI Travel Inspector.csproj" -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl poppler-utils tesseract-ocr tesseract-ocr-eng tesseract-ocr-osd tesseract-ocr-swe \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
RUN mkdir Data && chown $APP_UID Data

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
VOLUME /app/Data
USER $APP_UID

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s CMD curl -fsS http://localhost:8080/ -o /dev/null || exit 1

ENTRYPOINT ["dotnet", "AI Travel Inspector.dll"]
