# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# LuxDSP for linux/amd64 and linux/arm64, built from this repository and the
# library repositories cloned next to it, with the sox_ng2 release for the same
# architecture. Build from the folder that holds the clones:
#   docker build --platform linux/amd64,linux/arm64 --build-arg VERSION=<version> -f luxdsp/deploy/docker/Dockerfile -t ghcr.io/luxhpa/luxdsp .

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build

# Empty: the latest sox_ng2 release published on Codeberg.
ARG SOX_NG2_VERSION=
ARG VERSION=0.1.0
ARG TARGETARCH

WORKDIR /src
COPY luxdsp luxdsp
COPY luxprotocol luxprotocol
COPY luxapi luxapi
COPY luxslimproto luxslimproto
COPY luxroonbroker luxroonbroker
COPY luxdesign luxdesign

# The .NET runtime identifier is also the platform name of the sox_ng2 asset. The symbols go inside the assemblies,
# so the stack traces keep their line numbers.
RUN case "$TARGETARCH" in \
        amd64) rid=linux-x64 ;; \
        arm64) rid=linux-arm64 ;; \
        *) echo "unknown architecture: $TARGETARCH" >&2; exit 2 ;; \
    esac \
    && dotnet publish luxdsp/LuxDsp.Server/LuxDsp.Server.csproj -c Release -r "$rid" --self-contained \
        -p:Version="$VERSION" -p:DebugType=embedded -o /out \
    && sox_version="${SOX_NG2_VERSION:-$(curl -fsSL https://codeberg.org/api/v1/repos/sox_ng/sox_ng2/releases/latest \
        | sed -n 's/.*"tag_name": *"sox_ng2-\([^"]*\)".*/\1/p')}" \
    && test -n "$sox_version" \
    && release="https://codeberg.org/sox_ng/sox_ng2/releases/download/sox_ng2-$sox_version" \
    && asset="sox_ng2-$sox_version-$rid.tar.gz" \
    && mkdir /sox && cd /sox \
    && curl -fsSLO "$release/$asset" \
    && curl -fsSLO "$release/md5sum" \
    && grep " $asset\$" md5sum | md5sum -c - \
    && tar -xzf "$asset" --strip-components 1 \
    && cp bin/sox_ng2 /out/sox_ng2

# The documentation of the release archives: the man page, its PDF and the licenses of LuxDSP, of the .NET runtime
# inside the executable, of sox_ng2, of the Geist fonts and of the Lucide icons.
RUN mkdir -p /doc/licenses/luxdsp /doc/licenses/dotnet /doc/licenses/sox_ng2 /doc/licenses/geist /doc/licenses/lucide \
    && cp /src/luxdsp/docs/luxdsp.8 /src/luxdsp/docs/luxdsp.pdf /doc/ \
    && cp /src/luxdsp/LICENSE /doc/licenses/luxdsp/ \
    && cp /src/luxdesign/LuxHPA.Design/Fonts/OFL.txt /doc/licenses/geist/ \
    && cp /src/luxdesign/LuxHPA.Design/Icons/lucide/LICENSE /doc/licenses/lucide/ \
    && cp /usr/share/dotnet/LICENSE.txt /usr/share/dotnet/ThirdPartyNotices.txt /doc/licenses/dotnet/ \
    && cp /sox/doc/COPYING /sox/doc/COPYING.LESSER /sox/doc/copyright /doc/licenses/sox_ng2/ \
    && find /doc -type d -exec chmod 0755 {} + \
    && find /doc -type f -exec chmod 0644 {} +

FROM debian:13-slim

ARG VERSION=0.1.0

LABEL org.opencontainers.image.title="LuxDSP" \
      org.opencontainers.image.source="https://github.com/LuxHPA/luxdsp" \
      org.opencontainers.image.licenses="GPL-3.0-or-later" \
      org.opencontainers.image.version="${VERSION}"

# sox_ng2 links ALSA dynamically and loads the Vulkan loader at runtime; the
# self-contained .NET server needs OpenSSL, the CA certificates and ICU, with
# which it formats the pages of the interface. The Mesa Vulkan drivers drive
# the GPUs of /dev/dri, Intel and AMD on amd64; an NVIDIA GPU comes with its
# driver from the host through the NVIDIA Container Toolkit. The image keeps
# only hardware drivers, without Mesa's lavapipe CPU device, so the Vulkan
# engine finds a device only when the container receives the host's GPU, and
# the server runs on the CPU engine otherwise.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libasound2t64 libvulkan1 mesa-vulkan-drivers libssl3t64 libicu76 ca-certificates \
    && rm /usr/share/vulkan/icd.d/lvp_icd.json \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /out/ /opt/luxdsp/
# The image has no man, so the man page stays with the PDF in the documentation folder.
COPY --from=build /doc/ /usr/share/doc/luxdsp/

# The single-file executable extracts its native libraries at startup. The /tmp of the container, where only the
# server runs, is writable by any user the container runs as, the user of the compose file included, which has no
# home directory.
ENV DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp \
    LUXDSP_BIND=0.0.0.0:8790 \
    LUXDSP_DATA_DIR=/data

EXPOSE 8790
WORKDIR /data
ENTRYPOINT ["/opt/luxdsp/luxdsp"]
