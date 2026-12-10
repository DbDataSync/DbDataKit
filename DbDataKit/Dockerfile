# The dbdatakit console for Linux containers.
#   docker build -f DbDataKit/Dockerfile -t dbdatakit-console .        (run from the repository root: the build needs Shared/ too)
#   docker run -p 7800:7800 -v ./console-data:/data dbdatakit-console        (/data holds the users, sessions, invitations, the servers it manages, its signing key and its certificate)
# The first administrator redeems the invitation the console prints in its log and writes to /data/FIRST-RUN.txt; one more can be made at any time:
#   docker exec <container> dbdatakit-console user invite --email <their address> --url https://<the address people use>
# A server joins it with the command `setup invite` prints (or the console's Add a server screen), or at its start when the console's settings list it
# under setup.members (dist/compose/services.yml):
#   docker exec <container> dbdatakit-console setup invite gateway --url https://<the address the server reaches the console at>
# A passkey is bound to the address people open the console at, so tell it that address: add  --public-url https://<name>:7800  to the run command (the image says https://localhost:7800).
FROM node:24 AS web
WORKDIR /src/Shared/web
COPY Shared/web/package.json Shared/web/package-lock.json ./
COPY Shared/web/shell/package.json shell/package.json
COPY Shared/web/admin/package.json admin/package.json
COPY Shared/web/console/package.json console/package.json
RUN npm ci
COPY Shared/web .
# The docs of every module the console serves, the console's own in DbDataKit/docs among them (a module registers its folder in its package.json: Sync's is DbDataSync/docs, registered by the Workspace's package, with its pictures in DbDataSync/screenshots; Build's is DbDataBuild/docs, registered by the same package); the build fails without them.
COPY DbDataKit/docs /src/DbDataKit/docs
COPY DbDataSync/docs /src/DbDataSync/docs
COPY DbDataSync/screenshots /src/DbDataSync/screenshots
COPY DbDataBuild/docs /src/DbDataBuild/docs
RUN npm run build -w @dbdatakit/console

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props global.json bun.pin ./
COPY Shared Shared
COPY DbDataKit DbDataKit
RUN dotnet publish DbDataKit/src/DbDataKit.Server -c Release -r linux-x64 --self-contained false -p:SkipWebBuild=true -p:DebugType=none -p:DebugSymbols=false -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
COPY --from=web /src/Shared/web/console/dist ./wwwroot
# /join is where a compose file mounts its shared volume `join`: the console writes its members' join requests there (dist/compose/services.yml)
RUN mkdir /data /join && chown 1654:1654 /data /join
USER 1654
ENV DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/.net \
    DBDATAKIT_DATA_SERVER=/data \
    ASPNETCORE_HTTP_PORTS=
VOLUME /data
EXPOSE 7800
# the image listens on the console's default port, which a bare health check asks when the settings file pins no other
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 CMD ["dotnet", "/app/dbdatakit-console.dll", "health", "check"]
ENTRYPOINT ["dotnet", "/app/dbdatakit-console.dll", "server", "run", "--listen", "https://0.0.0.0:7800", "--public-url", "https://localhost:7800"]
