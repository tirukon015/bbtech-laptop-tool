#!/usr/bin/env bash
# Rebuilds the reference payload with the Windows tool's own code. Needs the image described in docs/BUILD.md
# (dotnet SDK 8 and mono). Run it when BBTech.Core's ITMS payload changes, then run the web tests.
set -euo pipefail
cd "$(dirname "$0")/../.."
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
git ls-files -z src/BBTech.Core Directory.Build.props | xargs -0 cp --parents -t "$work"
mkdir -p "$work/diag/contract"; cp -r diag/contract/generator "$work/diag/contract/"
echo "bb:x:$(id -u):$(id -g)::/tmp:/bin/sh" > "$work/passwd"
docker run --rm -u "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -v "$work/passwd:/etc/passwd:ro" -v "$work:/w" -w /w "${BBTECH_SDK_IMAGE:-bbtech-dev-sdk:local}" sh -ec '
  dotnet build diag/contract/generator -c Release -v q -nologo -p:EnableWindowsTargeting=true
  mono diag/contract/generator/bin/Release/net472/Generator.exe /w/payload.json /w/identity.json'
cp "$work/payload.json" diag/contract/windows-reference-payload.json
cp "$work/identity.json" diag/contract/windows-reference-identity.json
echo "Written: diag/contract/windows-reference-payload.json, windows-reference-identity.json"
