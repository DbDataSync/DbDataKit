# An Active Directory domain controller for tests: Samba 4 from Ubuntu 24.04's packages, run as an AD DC (testenv profile `samba-ad`). The realm,
# its accounts and their SPN are made when the container first starts (start.sh beside this file), not in the image, since Samba stores the DC's host
# name and address in the directory.
#
# Built, not pulled: no public image of a Samba AD DC is maintained by Samba or by a distribution; the ones on Docker Hub are personal projects. This
# is Ubuntu's own image and Ubuntu's own Samba packages.
#
# The build context is the repository root (testenv/docker-compose.yml), cut down by Dockerfile.dockerignore beside this file to the install script,
# the start script and the saved packages: scripts/apt-install.sh installs from .apt-archives/samba-ad when they were saved there (CI's
# .github/actions/apt-cache fills it from the stage apt-archives; testenv/samba-ad/fill-on-host.sh fills it from a host's own apt), from the package
# mirror with retries otherwise (docs/ci-lessons.md, "Package mirror outages").
# DOCKER_HUB: where Docker Hub images are pulled from (testenv/docker-compose.yml)
ARG DOCKER_HUB=mirror.gcr.io
ARG BASE=${DOCKER_HUB}/library/ubuntu:24.04
ARG APT_PACKAGES="samba samba-ad-dc samba-ad-provision samba-dsdb-modules samba-vfs-modules winbind krb5-user ldb-tools smbclient"

# The saved packages, as files: `docker build -f testenv/samba-ad/Dockerfile --target apt-archives --output type=local,dest=.apt-archives/samba-ad .`
FROM ${BASE} AS apt-fill
ARG APT_PACKAGES
RUN --mount=type=bind,source=scripts/apt-install.sh,target=/tmp/apt-install.sh bash /tmp/apt-install.sh --fill /out $APT_PACKAGES
FROM scratch AS apt-archives
COPY --from=apt-fill /out /

FROM ${BASE}
ARG APT_PACKAGES
# the whole build context is mounted, not copied: the saved packages are no layer of the image, and a context without them is not an error
RUN --mount=type=bind,target=/ctx bash /ctx/scripts/apt-install.sh --archives /ctx/.apt-archives/samba-ad --clean $APT_PACKAGES \
 && rm -f /etc/samba/smb.conf /etc/krb5.conf \
 && rm -rf /var/lib/samba/* /var/cache/samba/*
COPY --chmod=0755 testenv/samba-ad/start.sh /usr/local/bin/samba-ad-start
EXPOSE 53 88 389 464 636
CMD ["samba-ad-start"]
