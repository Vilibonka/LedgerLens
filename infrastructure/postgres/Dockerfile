FROM golang:1.27.4-alpine3.24@sha256:70bd7ddea8b6cbe5d6943cde279d6b67feb10cc924fb9100d1d8757c1575b280 AS gosu
RUN CGO_ENABLED=0 GOTOOLCHAIN=local GOBIN=/out go install -trimpath -ldflags '-d -w' \
    github.com/tianon/gosu@29b939aa5bd4dc588af765b8248f6e39150d2565

# Use a separate volume and a logical restore for data copied from Bookworm.
FROM postgres:18.7-alpine3.24@sha256:0115267ab5a509022df9319c77be365cef335adb71556c75f60f5360ee247e71 AS alpine-candidate
RUN apk add --no-cache --upgrade \
    'busybox>=1.37.0-r32' 'busybox-binsh>=1.37.0-r32' 'ssl_client>=1.37.0-r32' \
    'libcrypto3>=3.5.10-r0' 'libssl3>=3.5.10-r0' 'libxml2>=2.13.9-r5'
COPY --from=gosu --chmod=0755 /out/gosu /usr/local/bin/gosu
RUN gosu postgres true
USER postgres

# Keep the Bookworm profile available for existing volumes and migration rehearsals.
FROM postgres:18.7-bookworm@sha256:e742a2668255221388004f3a42b6150a2103f5054ab3a4a93ae9e4f01e551c35 AS bookworm
RUN apt-get update -qq \
    && apt-get install -y --no-install-recommends --only-upgrade \
        libpam-modules=1.5.2-6+deb12u3 \
        libpam-modules-bin=1.5.2-6+deb12u3 \
        libpam-runtime=1.5.2-6+deb12u3 \
        libpam0g=1.5.2-6+deb12u3 \
        libzstd1=1.5.4+dfsg2-5+deb12u1 \
        zlib1g=1:1.2.13.dfsg-1+deb12u1 \
        zstd=1.5.4+dfsg2-5+deb12u1 \
    && rm -rf /var/lib/apt/lists/*
COPY --from=gosu --chmod=0755 /out/gosu /usr/local/bin/gosu
RUN gosu postgres true
USER postgres
