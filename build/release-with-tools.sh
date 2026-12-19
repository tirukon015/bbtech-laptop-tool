#!/usr/bin/env bash
# The Laptop Tool WITH its bundled third-party tools: built, signed with the same certificate as the public build,
# checked, and (only then) offered to the USBs through the Hub. Run on the build server after the tag's
# "Release (Windows, signed)" workflow has passed.
#
#   build/release-with-tools.sh v2.8.0 [channel]        channel: preview (default) or stable
#
# Signing credentials are read from /etc/bbtech-release/signing.env (root-only; the same BBTECH_SIGN_* names as the
# GitHub secrets, plus BBTECH_PUBLISHER). This file is never in the repository.
set -euo pipefail
tag="${1:?usage: build/release-with-tools.sh vX.Y.Z [channel]}"; channel="${2:-preview}"; version="${tag#v}"
root="$(cd "$(dirname "$0")/.." && pwd)"; cd "$root"
conf=/etc/bbtech-release/signing.env
sudo test -f "$conf" || { echo "SIGNING IS NOT CONFIGURED: $conf does not exist. Nothing was built or published. See docs/CODE-SIGNING.md." >&2; exit 2; }
[ "$(git rev-parse "$tag^{commit}")" = "$(git rev-parse HEAD)" ] || { echo "Check out $tag first: the build must be the tagged commit." >&2; exit 2; }
[ -z "$(git status --porcelain)" ] || { echo "The working tree has changes. A release is built from the tag only." >&2; exit 2; }
[ -d artifacts/bundle ] || { echo "artifacts/bundle (the third-party tools) is missing." >&2; exit 2; }

out="dist/release-$version"; mkdir -p "$out"; exe="$out/BBTech Laptop Tool.exe"
docker run --rm -v "$root":/src -w /src bbtech-dev-sdk:local bash -c \
  "dotnet build src/BBTech.LaptopTool -c Release --no-incremental -p:EnableWindowsTargeting=true -p:SourceRevisionId=$(git rev-parse --short=12 HEAD) >/dev/null && chown -R $(id -u):$(id -g) /src/src"
cp "$(find src/BBTech.LaptopTool/bin/Release -name 'BBTech Laptop Tool.exe' | head -1)" "$exe"

# Sign: the credentials exist only in this subshell's environment.
( set -a; . <(sudo cat "$conf"); set +a; BBTECH_SIGN_RELEASE=1 build/sign.sh "$exe"; printf %s "${BBTECH_PUBLISHER:?BBTECH_PUBLISHER is not set in $conf}" > "$out/.publisher" )
publisher="$(cat "$out/.publisher")"; rm -f "$out/.publisher"

# Check: signature holds, publisher is ours, and it is the very certificate Windows already verified for this tag.
hub=/srv/apps/bbtech-inspection-hub/current/BBTech.Api
report="$("$hub" verify-release "$exe" "$publisher")" || { echo "$report"; echo "VERIFICATION FAILED. Nothing was published." >&2; exit 1; }
echo "$report"
mine="$(printf '%s\n' "$report" | sed -n 's/^thumbprint  : //p')"
verified="$(gh release download "$tag" -p release-verification.md -O - 2>/dev/null | sed -n 's/^| Certificate thumbprint | \([0-9A-F]*\) |$/\1/p' | head -1)"
[ -n "$verified" ] || { echo "The release $tag has no Windows verification report yet. Run the 'Release (Windows, signed)' workflow first." >&2; exit 1; }
[ "$mine" = "$verified" ] || { echo "This file's certificate ($mine) is not the one Windows verified for $tag ($verified). Nothing was published." >&2; exit 1; }
(cd "$out" && sha256sum "BBTech Laptop Tool.exe" > SHA256SUMS-with-tools.txt)

# Offer it to the USBs. The Hub checks the signature again and refuses an unsigned or foreign file on its own.
incoming=/srv/data/bbtech-inspection-hub/release-incoming.exe
sudo install -o bbtech-inspection-hub -g bbtech-inspection-hub -m 600 "$exe" "$incoming"
trap 'sudo rm -f "$incoming"' EXIT
# The Hub's own settings are read by systemd from its root-only file; they never appear on a command line.
sudo systemd-run --quiet --wait --pipe --collect -p User=bbtech-inspection-hub -p EnvironmentFile=/etc/bbtech-inspection-hub/hub.env \
  -p WorkingDirectory=/srv/apps/bbtech-inspection-hub/current "$hub" publish-release "$incoming" "$version" "$channel" "Signed by $publisher"
echo "Published $version to the '$channel' channel."
