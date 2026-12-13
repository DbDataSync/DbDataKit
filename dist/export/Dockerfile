# The export layer (plan 32 DBR16): a Gateway image that can export PDFs. It adds to a built image the shared libraries Chromium needs, the host font packages an
# administrator promises (none by default), and the export component (the pinned, hash-checked Chromium, the bundled fonts with their licences and the print page).
#   python3 dist/export_component.py stage --rid linux-x64 --out .export-component        (after scripts/fetch-chromium.sh, scripts/fetch-fonts.sh and npm run build:print)
#   docker build -f dist/export/Dockerfile --build-arg BASE_IMAGE=dbdatakit-gateway:dev -t dbdatakit-gateway-export:dev .      (from the repository root,
#   after the Gateway's image of dist/images, dist/images/Dockerfile.gateway)
#   --build-arg HOST_FONT_PACKAGES="fonts-noto-cjk"     only for host fonts the image promises in views.export.fonts.required; a host that promises none installs none
# The layer is a separate image so the base stays small (the browser is about 420 MB installed). Ubuntu packages only: the Gateway's image is built on
# ASP.NET Core's Ubuntu image, and the layer does not run a package manager outside apt. Without saved packages the build needs a package mirror (a
# proxy that blocks one fails here, naming the package). The layer installs as root and runs as the Gateway's own user again, 10102.
ARG BASE_IMAGE=dbdatakit-gateway:dev
# The libraries Chromium links against, installed by scripts/apt-install.sh from the build context's .apt-archives/export when it has them (CI's saved
# packages, filled from the stage apt-archives below by .github/actions/apt-cache), from the package mirror with retries otherwise. The newer Debian and
# Ubuntu renamed some with a t64 suffix and left the old name virtual; a virtual name with more than one provider (libasound2 on Ubuntu 24.04:
# libasound2t64 and liboss4-salsa-asound2) is refused by apt, so a package whose t64 name exists is installed by that name (--t64).
ARG EXPORT_PACKAGES="ca-certificates fontconfig libasound2 libatk-bridge2.0-0 libatk1.0-0 libcairo2 libcups2 libdbus-1-3 libdrm2 libexpat1 libgbm1 libglib2.0-0 libnspr4 libnss3 libpango-1.0-0 libx11-6 libxcb1 libxcomposite1 libxdamage1 libxext6 libxfixes3 libxkbcommon0 libxrandr2"
ARG HOST_FONT_PACKAGES=""

# The saved packages, as files: `docker build -f dist/export/Dockerfile --build-arg BASE_IMAGE=... --target apt-archives --output type=local,dest=.apt-archives/export .`
FROM ${BASE_IMAGE} AS apt-fill
USER root
ARG EXPORT_PACKAGES
ARG HOST_FONT_PACKAGES
RUN --mount=type=bind,source=scripts/apt-install.sh,target=/tmp/apt-install.sh bash /tmp/apt-install.sh --fill /out --t64 $EXPORT_PACKAGES $HOST_FONT_PACKAGES
FROM scratch AS apt-archives
COPY --from=apt-fill /out /

FROM ${BASE_IMAGE}
USER root
ARG EXPORT_PACKAGES
ARG HOST_FONT_PACKAGES
# the whole build context is mounted, not copied: the saved packages are no layer of the image, and a context without them is not an error
RUN --mount=type=bind,target=/ctx bash /ctx/scripts/apt-install.sh --archives /ctx/.apt-archives/export --t64 --clean $EXPORT_PACKAGES $HOST_FONT_PACKAGES
COPY .export-component /opt/dbdatakit/export
# A browser that cannot start (a library missing) fails the build, not the first export.
RUN browser="$(ls /opt/dbdatakit/export/.chromium/linux-x64/chrome-linux64/chrome)" \
    && chmod +x "$browser" \
    && if ldd "$browser" | grep -q "not found"; then ldd "$browser" | grep "not found"; exit 1; fi \
    && "$browser" --version
# Export is on in this image: the pinned browser, the print page and the bundled fonts of the component. A container forces --no-sandbox (it is logged).
ENV DBDATAKIT_Gateway__Views__Export__Mode=pinned \
    DBDATAKIT_Gateway__Views__Export__Pin=/opt/dbdatakit/export/chromium.pin \
    DBDATAKIT_Gateway__Views__Export__PageAssets=/opt/dbdatakit/export/print \
    DBDATAKIT_Gateway__Views__Export__Fonts__Directory=/opt/dbdatakit/export/.fonts \
    DBDATAKIT_Gateway__Views__Export__Fonts__Pin=/opt/dbdatakit/export/fonts.pin \
    DBDATAKIT_Gateway__Views__Export__NoSandbox=true
USER 10102:10102
