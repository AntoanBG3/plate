# Build context is the repository root: docker build -f docker/Dockerfile .
# Base images are pinned by digest; refresh them monthly for security patches (see README, "Updating base images").
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS build
WORKDIR /src
COPY src/Plate.Core/Plate.Core.csproj src/Plate.Core/
COPY src/Plate.Web/Plate.Web.csproj src/Plate.Web/
RUN dotnet restore src/Plate.Web/Plate.Web.csproj -r linux-x64
COPY src/ src/
# The Git commit, passed by CI or tools/deploy.sh (.git is not in the build context); reports and errors carry it.
ARG APP_VERSION=unknown
RUN dotnet publish src/Plate.Web/Plate.Web.csproj -c Release -o /app --no-restore -r linux-x64 --self-contained false -p:UseAppHost=false \
    -p:InformationalVersion=$APP_VERSION -p:IncludeSourceRevisionInInformationalVersion=false

# chiseled-extra includes ICU and time zone data (Europe/Sofia, Bulgarian text). No shell, no package manager.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:d423e62cc92855b5bfcd0ddde7d03d11731d5e689ec82f7e93a1756302a400a8
WORKDIR /app
COPY --from=build /app .
COPY LICENSE .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Plate.Web.dll"]
