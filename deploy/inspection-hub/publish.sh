#!/usr/bin/env bash
# Builds a self-contained Linux build of the bbtech Inspection Hub (no .NET install needed on the server).
# Output: deploy/inspection-hub/out/bbtech-inspection-hub-<version>-linux-x64.tar.gz and its SHA-256.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
version="$(git -C "$root" describe --tags --always --dirty)"
out="$here/out/bbtech-inspection-hub-$version-linux-x64"
rm -rf "$out"
dotnet publish "$root/server/BBTech.Api/BBTech.Api.csproj" -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=false -p:DebugType=none -o "$out"
rm -f "$out"/appsettings.Development.json
# Operations scripts travel with the release (backup, restore, health check).
mkdir -p "$out/deploy" && cp "$here"/backup.sh "$here"/restore.sh "$here"/healthcheck.sh "$out/deploy/" && chmod +x "$out"/deploy/*.sh
tar -C "$here/out" -czf "$out.tar.gz" "$(basename "$out")"
(cd "$here/out" && sha256sum "$(basename "$out").tar.gz" | tee "$(basename "$out").tar.gz.sha256")
