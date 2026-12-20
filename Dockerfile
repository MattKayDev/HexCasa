FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG HEXCASA_VERSION=0.15.1.2
WORKDIR /src
COPY ["HexCasa.csproj", "./"]
RUN dotnet restore "HexCasa.csproj"
COPY . .
RUN dotnet publish "HexCasa.csproj" -c Release -o /app/publish /p:UseAppHost=false /p:InformationalVersion=${HEXCASA_VERSION}

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

LABEL org.opencontainers.image.source="https://github.com/MattKayDev/HexCasa"
LABEL org.opencontainers.image.title="HexCasa"
LABEL org.opencontainers.image.description="HexOS-inspired custom Blazor Web UI for CasaOS"

EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
ENV CASAOS_URL=http://host.docker.internal:80

COPY --from=build /app/publish .
USER $APP_UID

ENTRYPOINT ["dotnet", "HexCasa.dll"]
