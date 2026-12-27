FROM mcr.microsoft.com/dotnet/sdk:10.0 AS compilacion
WORKDIR /repo
COPY Directory.Build.props nuget.config ./
COPY src/ src/
RUN dotnet publish src/ZeroDeployer.Api -c Release -o /app

FROM docker:28-cli AS docker

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update && apt-get install -y --no-install-recommends git && rm -rf /var/lib/apt/lists/*
COPY --from=docker /usr/local/bin/docker /usr/local/bin/docker
COPY --from=docker /usr/local/libexec/docker/cli-plugins/docker-buildx /usr/local/libexec/docker/cli-plugins/docker-buildx
WORKDIR /app
COPY --from=compilacion /app .
# Se ejecuta como root: necesita el socket de Docker, que ya equivale a ser root en el servidor.
EXPOSE 8080
ENTRYPOINT ["dotnet", "ZeroDeployer.Api.dll"]
