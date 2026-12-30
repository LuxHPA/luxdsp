# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# LuxDSP for linux/amd64 and linux/arm64, built from this repository and the
# library repositories cloned next to it, with the sox_ng2 release for the same
# architecture. Build from the folder that holds the clones:
#   docker build --platform linux/amd64,linux/arm64 --build-arg VERSION=<version> -f luxdsp/deploy/docker/Dockerfile -t ghcr.io/luxhpa/luxdsp .

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build

# The C compilers for the Lua library of the server: the one of the build host and the cross compilers, so both
# architectures share this layer.
RUN apt-get update \
    && apt-get install -y --no-install-recommends gcc libc6-dev \
       gcc-x86-64-linux-gnu libc6-dev-amd64-cross gcc-aarch64-linux-gnu libc6-dev-arm64-cross \
    && rm -rf /var/lib/apt/lists/*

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

# The program goes in /out and its documents and licenses in /doc, as in the release archives, with SOX_NG2_VERSION read
# from the environment.
RUN bash luxdesign/packaging/container.sh luxdsp /src "$TARGETARCH" "$VERSION"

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
# driver from the host through the NVIDIA Container Toolkit. Mesa comes from
# the Debian backports: up to 26.0.6 its Raspberry Pi driver compiles the FFT
# shaders of sox_ng2 in an endless loop. The image keeps
# only hardware drivers, without Mesa's lavapipe CPU device, so the Vulkan
# engine finds a device only when the container receives the host's GPU, and
# the server runs on the CPU engine otherwise.
RUN echo "deb http://deb.debian.org/debian trixie-backports main" > /etc/apt/sources.list.d/backports.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends libasound2t64 libvulkan1 mesa-vulkan-drivers/trixie-backports libssl3t64 libicu76 ca-certificates \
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
