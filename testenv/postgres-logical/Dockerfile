# PostgreSQL with the wal2json output plugin, for the logical-decoding reader (PgLogicalSlotReader) (testenv profile `postgres-logical`).
#
# A build step rather than an image swap, because there is no longer a well-known public image that
# carries wal2json. Debezium's postgres images are the usual answer and stopped being one: as of
# Debezium 3.x their Dockerfile builds `decoderbufs` and nothing else. Checked rather than assumed.
#
# Debian rather than the -alpine base the compose file used before this: the official postgres image
# already has the PGDG apt repository configured, and PGDG publishes wal2json as a package — so this
# is one `apt-get install` with no compiler, no headers and no source checkout, which is a great deal
# less to go wrong than building an extension from source against an Alpine base whose PostgreSQL
# headers come from a different package set than its server does.
#
# The build context is the repository root (testenv/docker-compose.yml), cut down by Dockerfile.dockerignore beside this file to the install script and
# the saved packages: scripts/apt-install.sh installs from .apt-archives/postgres-logical when CI saved them (.github/actions/apt-cache fills it from
# the stage apt-archives), from the package mirror with retries otherwise (docs/ci-lessons.md, "Package mirror outages").
ARG APT_PACKAGES="postgresql-17-wal2json"
# DOCKER_HUB: where Docker Hub images are pulled from (testenv/docker-compose.yml)
ARG DOCKER_HUB=mirror.gcr.io

# The saved packages, as files: `docker build -f testenv/postgres-logical/Dockerfile --target apt-archives --output type=local,dest=.apt-archives/postgres-logical .`
FROM ${DOCKER_HUB}/library/postgres:17 AS apt-fill
ARG APT_PACKAGES
RUN --mount=type=bind,source=scripts/apt-install.sh,target=/tmp/apt-install.sh bash /tmp/apt-install.sh --fill /out $APT_PACKAGES
FROM scratch AS apt-archives
COPY --from=apt-fill /out /

FROM ${DOCKER_HUB}/library/postgres:17
ARG APT_PACKAGES
RUN --mount=type=bind,target=/ctx bash /ctx/scripts/apt-install.sh --archives /ctx/.apt-archives/postgres-logical --clean $APT_PACKAGES
