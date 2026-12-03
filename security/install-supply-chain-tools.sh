#!/usr/bin/env bash
set -euo pipefail

install_dir=${1:?Provide the tool installation directory}
archive="$install_dir/trivy.tar.gz"
validator="$install_dir/cyclonedx"

curl --fail --silent --show-error --location \
    https://github.com/aquasecurity/trivy/releases/download/v0.76.2/trivy_0.76.2_Linux-64bit.tar.gz \
    --output "$archive"
printf '%s  %s\n' bc0fc726e017b8927a62b2d3531d7a84ee01769daf5c99ed866dced54089fdbf "$archive" | sha256sum --check
tar -xzf "$archive" -C "$install_dir" trivy

curl --fail --silent --show-error --location \
    https://github.com/CycloneDX/cyclonedx-cli/releases/download/v0.33.1/cyclonedx-linux-x64 \
    --output "$validator"
printf '%s  %s\n' bfc8b2538da86fe239bc53658bbb63c1c8c510a293c1e6891aa5bea5d3c58746 "$validator" | sha256sum --check
chmod +x "$validator"
