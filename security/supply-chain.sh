#!/usr/bin/env bash
set -euo pipefail
umask 077
cd "$(dirname "$0")/.."

report_dir=${1:-artifacts/m9/supply-chain}
application_image=${2:-ledgerlens-security-image}
database_image=${3:-ledgerlens-security-db}
mkdir -p "$report_dir"
report_dir=$(cd "$report_dir" && pwd)
snapshot=$(mktemp -d)
trap 'rm -rf -- "$snapshot"' EXIT

git ls-files --cached --others --exclude-standard -z |
    tar --null -T - -cf - |
    tar -xf - -C "$snapshot"

trivy fs --scanners vuln,misconfig --list-all-pkgs --format json --timeout 5m --no-progress \
    --output "$report_dir/repository.json" "$snapshot"
trivy fs --format cyclonedx --timeout 5m --no-progress \
    --output "$report_dir/repository.cdx.json" "$snapshot"

for component in application database; do
    image="$application_image"
    [[ $component != database ]] || image="$database_image"
    trivy image --scanners vuln --list-all-pkgs --image-src docker --format json --timeout 5m --no-progress \
        --output "$report_dir/$component.json" "$image"
    trivy image --image-src docker --format cyclonedx --timeout 5m --no-progress \
        --output "$report_dir/$component.cdx.json" "$image"
done

trivy version --format json > "$report_dir/tool.json"
python3 security/check-advisories.py trivy "$report_dir"/{repository,application,database}.json
